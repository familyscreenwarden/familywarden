using System.Diagnostics;
using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Text;
using FamilyScreenWarden.Core;
using FamilyScreenWarden.Service;
using Microsoft.Win32;
using Xunit;

namespace FamilyScreenWarden.Service.Tests;

/// <summary>These need real Windows (the runner), so they check the parts that talk to the operating system.</summary>
public class WindowsTests
{
    private static int MySession => Process.GetCurrentProcess().SessionId;

    [Fact]
    public void Session_user_name_is_read_as_unicode()
    {
        // The service finds the kid by this name. Read with the ANSI call it came back garbled.
        var name = Sessions.UserOf(MySession);
        if (MySession == 0 || string.IsNullOrEmpty(name)) return; // a runner without a signed-in session
        Assert.Equal(Environment.UserName, name, ignoreCase: true);
        Assert.NotNull(Sessions.Find(Environment.UserName));
    }

    private static async Task<(HttpListener Listener, int Port)> Origin()
    {
        var port = FreePort();
        var l = new HttpListener();
        l.Prefixes.Add($"http://localhost:{port}/");
        l.Start();
        _ = Task.Run(async () =>
        {
            while (l.IsListening)
            {
                try
                {
                    var c = await l.GetContextAsync();
                    var b = Encoding.UTF8.GetBytes("hello");
                    c.Response.ContentLength64 = b.Length;
                    await c.Response.OutputStream.WriteAsync(b);
                    c.Response.Close();
                }
                catch { break; }
            }
        });
        return (l, port);
    }

    private static int FreePort()
    {
        var t = new TcpListener(IPAddress.Loopback, 0);
        t.Start();
        var p = ((IPEndPoint)t.LocalEndpoint).Port;
        t.Stop();
        return p;
    }

    private static (FilterProxy Proxy, int Port, CancellationTokenSource Cts) StartProxy(int? kidSession, IReadOnlyList<SiteRule> sites, bool blockAll = false)
    {
        var port = FreePort();
        var cts = new CancellationTokenSource();
        var kid = new KidFilter(() => (blockAll, sites, TimeSpan.FromHours(12)), _ => { }, () => null);
        var proxy = new FilterProxy(port, () => kidSession != null, session => session == kidSession ? kid : null);
        _ = Task.Run(() => proxy.Run(cts.Token));
        Thread.Sleep(400);
        return (proxy, port, cts);
    }

    private static HttpClient Via(int proxyPort) => new(new HttpClientHandler { Proxy = new WebProxy($"http://127.0.0.1:{proxyPort}", false), UseProxy = true }) { Timeout = TimeSpan.FromSeconds(15) };

    [Fact]
    public async Task KidCanOpenAnAllowedSiteOverHttp()
    {
        var (origin, oport) = await Origin();
        var (_, pport, cts) = StartProxy(MySession, new[] { new SiteRule { Host = "localhost" } });
        try
        {
            using var http = Via(pport);
            Assert.Equal("hello", await http.GetStringAsync($"http://localhost:{oport}/"));
        }
        finally { cts.Cancel(); origin.Stop(); }
    }

    [Fact]
    public async Task KidIsStoppedAtASiteThatIsNotAllowed()
    {
        var (origin, oport) = await Origin();
        var (_, pport, cts) = StartProxy(MySession, new[] { new SiteRule { Host = "khanacademy.org" } });
        try
        {
            using var http = Via(pport);
            var r = await http.GetAsync($"http://localhost:{oport}/");
            Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
            Assert.Contains("This site is blocked", await r.Content.ReadAsStringAsync());
        }
        finally { cts.Cancel(); origin.Stop(); }
    }

    [Fact]
    public async Task EverythingIsBlockedWhenTheTimeIsUp()
    {
        var (origin, oport) = await Origin();
        var (_, pport, cts) = StartProxy(MySession, new[] { new SiteRule { Host = "localhost" } }, blockAll: true);
        try
        {
            using var http = Via(pport);
            Assert.Equal(HttpStatusCode.Forbidden, (await http.GetAsync($"http://localhost:{oport}/")).StatusCode);
        }
        finally { cts.Cancel(); origin.Stop(); }
    }

    [Fact]
    public async Task SomeoneElsesBrowserIsNotFiltered()
    {
        var (origin, oport) = await Origin();
        var (_, pport, cts) = StartProxy(MySession + 1000, Array.Empty<SiteRule>());
        try
        {
            using var http = Via(pport);
            Assert.Equal("hello", await http.GetStringAsync($"http://localhost:{oport}/"));
        }
        finally { cts.Cancel(); origin.Stop(); }
    }

    [Fact]
    public async Task HttpsTunnelsAreChecked()
    {
        var (origin, oport) = await Origin();
        var (_, pport, cts) = StartProxy(MySession, new[] { new SiteRule { Host = "localhost" } });
        try
        {
            using var c = new TcpClient();
            await c.ConnectAsync("127.0.0.1", pport);
            var s = c.GetStream();
            await s.WriteAsync(Encoding.ASCII.GetBytes($"CONNECT localhost:{oport} HTTP/1.1\r\nHost: localhost:{oport}\r\n\r\n"));
            var buf = new byte[512];
            var n = await s.ReadAsync(buf);
            Assert.StartsWith("HTTP/1.1 200", Encoding.ASCII.GetString(buf, 0, n));
            await s.WriteAsync(Encoding.ASCII.GetBytes($"GET / HTTP/1.1\r\nHost: localhost:{oport}\r\nConnection: close\r\n\r\n"));
            var sb = new StringBuilder();
            var stop = DateTime.UtcNow.AddSeconds(10);
            while (DateTime.UtcNow < stop && !sb.ToString().Contains("hello")) { n = await s.ReadAsync(buf); if (n == 0) break; sb.Append(Encoding.ASCII.GetString(buf, 0, n)); }
            Assert.Contains("hello", sb.ToString());
        }
        finally { cts.Cancel(); origin.Stop(); }

        var (_, p2, cts2) = StartProxy(MySession, Array.Empty<SiteRule>());
        try
        {
            using var c = new TcpClient();
            await c.ConnectAsync("127.0.0.1", p2);
            var s = c.GetStream();
            await s.WriteAsync(Encoding.ASCII.GetBytes("CONNECT example.com:443 HTTP/1.1\r\nHost: example.com:443\r\n\r\n"));
            var buf = new byte[512];
            var n = await s.ReadAsync(buf);
            Assert.StartsWith("HTTP/1.1 403", Encoding.ASCII.GetString(buf, 0, n));
        }
        finally { cts2.Cancel(); }
    }

    [Fact]
    public void FindsProgramsInASessionAndTheirPaths()
    {
        var mine = Sessions.ProcessesIn(MySession);
        Assert.Contains(mine, p => p.Pid == Environment.ProcessId);
        var me = mine.First(p => p.Pid == Environment.ProcessId);
        Assert.True(me.Path.Contains('\\'));
        Assert.EndsWith(".exe", me.Name);
    }

    [Fact]
    public void AnUnknownProgramIsClassifiedAsBlockedAndWindowsOnesAreLeftAlone()
    {
        var all = Sessions.ProcessesIn(MySession);
        var result = ProcessPolicy.ClassifyAll(all, new List<AppRule>(), Paths.SystemRoot);
        Assert.Contains(result, c => c.Verdict == Verdict.Ignore && c.Proc.Path.StartsWith(Paths.SystemRoot, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(result, c => c.Proc.Pid == Environment.ProcessId && c.Verdict == Verdict.Block);
    }

    [Fact]
    public void CanCloseAProgram()
    {
        var p = Process.Start(new ProcessStartInfo("powershell.exe", "-NoProfile -Command Start-Sleep 60") { CreateNoWindow = true, UseShellExecute = false })!;
        Assert.False(p.HasExited);
        Assert.True(Sessions.Kill(p.Id));
        Assert.True(p.WaitForExit(10000));
    }

    [Fact]
    public void FindsNoSessionForAnUnknownUser() => Assert.Null(Sessions.Find("nobody-" + Guid.NewGuid().ToString("N")));

    [Fact]
    public void SecretsRoundTripThroughWindowsProtection()
    {
        var s = "tok-" + Guid.NewGuid();
        var enc = Config.Protect(s);
        Assert.NotEqual(s, enc);
        Assert.Equal(s, Config.Unprotect(enc));
    }

    [Fact]
    public void ScansInstalledPrograms()
    {
        var apps = Installed.Scan(null);
        Assert.NotEmpty(apps);
        Assert.All(apps, a => Assert.False(string.IsNullOrWhiteSpace(a.Name)));
    }

    [Fact]
    public void BrowserPoliciesAreWrittenAndRemoved()
    {
        Browsers.Apply(18741);
        using (var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Google\Chrome"))
        {
            Assert.Equal("127.0.0.1:18741", k!.GetValue("ProxyServer"));
            Assert.Equal("fixed_servers", k.GetValue("ProxyMode"));
        }
        using (var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Edge")) Assert.Equal("127.0.0.1:18741", k!.GetValue("ProxyServer"));
        Browsers.Remove();
        using var after = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Google\Chrome");
        Assert.Null(after?.GetValue("ProxyServer"));
    }

    [Fact]
    public async Task ThePipeAnswersTheLockScreen()
    {
        // The service learns the caller's Windows session from Windows itself.
        var mine = System.Diagnostics.Process.GetCurrentProcess().SessionId;
        var host = new PipeHost((r, session) => Task.FromResult(new PipeReply { Ok = r.Cmd == "status" && session == mine, Message = "got " + r.Code }));
        using var cts = new CancellationTokenSource();
        _ = Task.Run(() => host.Run(cts.Token));
        try
        {
            await Task.Delay(300);
            using var c = new NamedPipeClientStream(".", PipeNames.Service, PipeDirection.InOut, PipeOptions.Asynchronous);
            await c.ConnectAsync(5000);
            await c.WriteAsync(Encoding.UTF8.GetBytes(Json.To(new PipeRequest { Cmd = "status", Code = "x" }) + "\n"));
            await c.FlushAsync();
            using var rd = new StreamReader(c, Encoding.UTF8);
            var reply = Json.From<PipeReply>((await rd.ReadLineAsync())!)!;
            Assert.True(reply.Ok);
            Assert.Equal("got x", reply.Message);
        }
        finally { cts.Cancel(); }
    }

    [Fact]
    public void AVersion10ConfigMovesIntoTheKidsList()
    {
        var c = Json.From<Config>("""{"serverUrl":"https://warden.example","windowsUser":"emma","computerId":"c1","observeOnly":true,"tokenProtected":"t","secretProtected":"s"}""")!;
        Assert.True(c.Upgrade());
        Assert.Single(c.Kids);
        Assert.Equal("emma", c.Kids[0].WindowsUser);
        Assert.Equal("c1", c.Kids[0].ComputerId);
        Assert.True(c.Kids[0].ObserveOnly);
        Assert.Null(c.TokenProtected);
        using var saved = System.Text.Json.JsonDocument.Parse(Json.To(c));
        Assert.False(saved.RootElement.TryGetProperty("windowsUser", out _)); // the old fields aren't written again
        Assert.False(c.Upgrade()); // only once
    }
}
