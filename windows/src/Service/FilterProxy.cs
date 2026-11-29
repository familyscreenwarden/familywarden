using System.Net;
using System.Net.Sockets;
using System.Text;
using FamilyScreenWarden.Core;

namespace FamilyScreenWarden.Service;

/// <summary>
/// A small web proxy on this computer. Browsers are forced to use it (see Browsers). Connections that belong to the kid's
/// Windows session may only reach allowed sites (the kid's list, or with a filtered web anything that isn't blocked);
/// everyone else's pass straight through.
/// It sees host names only (it never opens encrypted traffic).
/// </summary>
/// <summary>One kid's website rules, for connections from that kid's Windows session.</summary>
internal sealed record KidFilter(Func<(bool BlockAll, IReadOnlyList<SiteRule> Sites, TimeSpan Now)> Rules, Action<string> OnBlocked, Func<SafeSearchInfo?> SafeSearch, Func<WebInfo?>? Web = null);

internal sealed class FilterProxy
{
    private readonly int _port;
    private readonly Func<bool> _anyKid;
    private readonly Func<int, KidFilter?> _kidFor;

    /// <param name="anyKid">Is any kid signed in? (If not, nothing is looked up.)</param>
    /// <param name="kidFor">The kid whose Windows session this is, or null for grown-ups.</param>
    public FilterProxy(int port, Func<bool> anyKid, Func<int, KidFilter?> kidFor)
    {
        _port = port;
        _anyKid = anyKid;
        _kidFor = kidFor;
    }

    public async Task Run(CancellationToken ct)
    {
        var listener = new TcpListener(IPAddress.Loopback, _port);
        listener.Start(256);
        Log.Write($"Website filter listening on 127.0.0.1:{_port}");
        using var reg = ct.Register(() => listener.Stop());
        while (!ct.IsCancellationRequested)
        {
            TcpClient c;
            try { c = await listener.AcceptTcpClientAsync(ct); }
            catch (Exception) when (ct.IsCancellationRequested) { break; }
            catch (Exception e) { Log.Write("Proxy accept: " + e.Message); await Task.Delay(500, CancellationToken.None); continue; }
            _ = Task.Run(() => Handle(c, ct), ct);
        }
        listener.Stop();
    }

    private KidFilter? KidOf(TcpClient c)
    {
        if (!_anyKid()) return null;
        var remote = (IPEndPoint)c.Client.RemoteEndPoint!;
        var session = Sessions.SessionOfLocalClient(remote.Port, _port);
        return session < 0 ? null : _kidFor(session);
    }

    private async Task Handle(TcpClient client, CancellationToken ct)
    {
        using var _c = client;
        try
        {
            client.NoDelay = true;
            var stream = client.GetStream();
            var (head, extra) = await ReadHead(stream, ct);
            if (head == null) return;
            var lines = head.Split("\r\n");
            var first = lines[0].Split(' ');
            if (first.Length < 3) return;
            var method = first[0].ToUpperInvariant();
            var target = first[1];
            var isConnect = method == "CONNECT";
            var host = SiteMatcher.HostOf(target);
            var port = isConnect ? PortOf(target, 443) : PortOfUrl(target);

            var kid = KidOf(client);
            if (kid != null)
            {
                var r = kid.Rules();
                if (r.BlockAll || SiteMatcher.IsBlocked(host, r.Sites, kid.Web?.Invoke(), r.Now))
                {
                    // Not just "time's up": remember the site, so a grown-up can allow it from "Blocked lately".
                    if (!r.BlockAll) { try { kid.OnBlocked(SiteMatcher.Normalize(host)); } catch { } }
                    await Deny(stream, isConnect, host, ct);
                    return;
                }
            }

            // SafeSearch / YouTube Restricted Mode: connect to the provider's safe address (kid only).
            var connectTo = kid != null ? SafeSearch.Upstream(host, kid.SafeSearch()) : host;
            using var upstream = new TcpClient { NoDelay = true };
            await upstream.ConnectAsync(connectTo, port, ct);
            var up = upstream.GetStream();
            if (isConnect)
            {
                await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 Connection Established\r\n\r\n"), ct);
                if (extra.Length > 0) await up.WriteAsync(extra, ct);
            }
            else
            {
                // One request per connection, so a second request can't slip to another site on a connection we already approved.
                var sb = new StringBuilder();
                sb.Append(lines[0]).Append("\r\n");
                for (var i = 1; i < lines.Length; i++)
                {
                    var l = lines[i];
                    if (l.Length == 0) continue;
                    if (l.StartsWith("Proxy-Connection:", StringComparison.OrdinalIgnoreCase) || l.StartsWith("Connection:", StringComparison.OrdinalIgnoreCase) || l.StartsWith("Keep-Alive:", StringComparison.OrdinalIgnoreCase)) continue;
                    sb.Append(l).Append("\r\n");
                }
                sb.Append("Connection: close\r\n\r\n");
                await up.WriteAsync(Encoding.ASCII.GetBytes(sb.ToString()), ct);
                if (extra.Length > 0) await up.WriteAsync(extra, ct);
            }
            var a = stream.CopyToAsync(up, ct);
            var b = up.CopyToAsync(stream, ct);
            await Task.WhenAny(a, b);
        }
        catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or ObjectDisposedException) { /* a connection ended; normal */ }
        catch (Exception e) { Log.Write("Proxy: " + e.Message); }
    }

    private static int PortOf(string hostPort, int def)
    {
        if (hostPort.StartsWith("[")) { var i = hostPort.LastIndexOf("]:", StringComparison.Ordinal); return i > 0 && int.TryParse(hostPort[(i + 2)..], out var p6) ? p6 : def; }
        var c = hostPort.LastIndexOf(':');
        return c > 0 && hostPort.IndexOf(':') == c && int.TryParse(hostPort[(c + 1)..], out var p) ? p : def;
    }

    private static int PortOfUrl(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var u)) return u.Port;
        return 80;
    }

    private static async Task Deny(NetworkStream s, bool connect, string host, CancellationToken ct)
    {
        // The "This site is blocked" page, in the Family Screen Warden look. It is one small page with nothing to load
        // (no fonts, no pictures from anywhere), because it is the answer to a request that isn't allowed out.
        string body = "<!doctype html><html lang=\"en\"><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"><title>This site is blocked</title>" +
            "<body style=\"margin:0;min-height:100vh;display:flex;align-items:center;justify-content:center;background:#04060f;color:#eef1fb;font-family:'Segoe UI',system-ui,sans-serif\">" +
            "<main style=\"width:min(440px,92vw);padding:28px;border:1px solid #141b3f;border-radius:10px;background:#080c22;text-align:center\">" +
            "<svg viewBox=\"0 0 120 140\" width=\"60\" height=\"70\" role=\"img\" aria-label=\"Family Screen Warden\"><path d=\"M60 8 L112 26 V68 C112 100 90 122 60 132 C30 122 8 100 8 68 V26 Z\" fill=\"none\" stroke=\"#fbbf24\" stroke-width=\"9\" stroke-linejoin=\"round\"/><path d=\"M82 46 H46 V68 H74 V92 H38\" fill=\"none\" stroke=\"#fbbf24\" stroke-width=\"8\" stroke-linecap=\"round\" stroke-linejoin=\"round\"/></svg>" +
            "<h1 style=\"margin:14px 0 6px;font-size:24px;font-weight:600\">This site is blocked</h1>" +
            "<p style=\"margin:0 0 14px;padding:8px 12px;border-radius:8px;background:#0e1433;color:#fbbf24;overflow-wrap:anywhere\">" + WebUtility.HtmlEncode(host) + "</p>" +
            "<p style=\"margin:0;color:#8e9ac0;line-height:1.5\">Your family's rules don't allow it (the same rules as your phone). Ask a grown-up if you need it.</p></main></body></html>";
        var bytes = Encoding.UTF8.GetBytes(body);
        var head = $"HTTP/1.1 403 Forbidden\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {(connect ? 0 : bytes.Length)}\r\nConnection: close\r\n\r\n";
        await s.WriteAsync(Encoding.ASCII.GetBytes(head), ct);
        if (!connect) await s.WriteAsync(bytes, ct);
    }

    /// <summary>Reads up to the blank line that ends the request head. Anything after it (a request body, or the first bytes of a tunnel) comes back as extra.</summary>
    private static async Task<(string? Head, byte[] Extra)> ReadHead(NetworkStream s, CancellationToken ct)
    {
        var buf = new byte[16384];
        var len = 0;
        while (len < buf.Length)
        {
            var n = await s.ReadAsync(buf.AsMemory(len, buf.Length - len), ct);
            if (n == 0) return (null, Array.Empty<byte>());
            len += n;
            var end = IndexOfHeadEnd(buf, len);
            if (end >= 0)
            {
                var head = Encoding.ASCII.GetString(buf, 0, end);
                return (head, buf.AsSpan(end + 4, len - end - 4).ToArray());
            }
        }
        return (null, Array.Empty<byte>());
    }

    private static int IndexOfHeadEnd(byte[] b, int len)
    {
        for (var i = 0; i + 3 < len; i++)
            if (b[i] == '\r' && b[i + 1] == '\n' && b[i + 2] == '\r' && b[i + 3] == '\n') return i;
        return -1;
    }
}
