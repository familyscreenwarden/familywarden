using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace FamilyScreenWarden.Core;

public sealed class WardenApiException : Exception
{
    public HttpStatusCode? Status { get; }
    /// <summary>True when the server answered (even with an error); false when it couldn't be reached.</summary>
    public bool Reached { get; }
    public WardenApiException(string message, HttpStatusCode? status, bool reached) : base(message) { Status = status; Reached = reached; }
}

/// <summary>
/// Everything the app says to the Family Screen Warden server goes through this class and nowhere else (the setup
/// wizard, the service's sync loop, the launcher's taps, the updater's download). The endpoints are listed in
/// windows/SERVER-CONTRACT.md: POST /api/warden/* with JSON, and the installer download.
/// </summary>
public sealed class WardenApi
{
    private readonly HttpClient _http;

    public WardenApi(string serverUrl, string? token = null, HttpMessageHandler? handler = null)
    {
        _http = handler == null ? new HttpClient() : new HttpClient(handler);
        _http.BaseAddress = new Uri(serverUrl.TrimEnd('/') + "/");
        _http.Timeout = TimeSpan.FromSeconds(20);
        if (!string.IsNullOrEmpty(token)) _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
    }

    private async Task<string> Post(string path, object body, CancellationToken ct)
    {
        HttpResponseMessage r;
        try
        {
            r = await _http.PostAsync("api/warden/" + path, new StringContent(Json.To(body), Encoding.UTF8, "application/json"), ct);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            throw new WardenApiException("Can't reach Family Screen Warden.", null, false);
        }
        var text = await r.Content.ReadAsStringAsync(ct);
        if (!r.IsSuccessStatusCode)
        {
            string msg = "Family Screen Warden said no.";
            try { using var d = System.Text.Json.JsonDocument.Parse(text); if (d.RootElement.TryGetProperty("error", out var e)) msg = e.GetString() ?? msg; } catch { }
            throw new WardenApiException(msg, r.StatusCode, true);
        }
        return text;
    }

    public async Task<PairResult> Pair(string code, string version, CancellationToken ct = default)
        => Json.From<PairResult>(await Post("pair", new { code, version }, ct))!;

    /// <summary>The setup wizard: is the code good, and which kids can use this PC.</summary>
    public async Task<SetupCheck> SetupCheck(string code, CancellationToken ct = default)
        => Json.From<SetupCheck>(await Post("setup/check", new { code }, ct))!;

    /// <summary>The setup wizard: pair the picked kids and save the choices (the body is the server's /setup/pair input).</summary>
    public async Task<SetupPairResult> SetupPair(object body, CancellationToken ct = default)
        => Json.From<SetupPairResult>(await Post("setup/pair", body, ct))!;

    public async Task<Snapshot> Sync(string version, (string Day, int General, Dictionary<string, int> Apps)? usage, IEnumerable<InstalledApp>? installed, IEnumerable<long> unlocksUsed, CancellationToken ct = default, IEnumerable<object>? blocked = null, IEnumerable<object>? blockedSites = null, string? shutdownAck = null, object? live = null, IDictionary<string, object?>? extra = null)
    {
        var body = new Dictionary<string, object?> { ["version"] = version, ["unlocksUsed"] = unlocksUsed.ToArray() };
        if (blocked != null) body["blocked"] = blocked.ToArray();
        if (blockedSites != null) body["blockedSites"] = blockedSites.ToArray();
        if (shutdownAck != null) body["shutdownAck"] = shutdownAck;
        if (live != null) body["live"] = live;
        if (extra != null) foreach (var (k, v) in extra) if (v != null) body[k] = v;
        if (usage is { } u) body["usage"] = new { day = u.Day, generalSeconds = u.General, appSeconds = u.Apps };
        if (installed != null) body["installed"] = installed.ToArray();
        return Json.From<Snapshot>(await Post("sync", body, ct))!;
    }

    public async Task<RequestResult> Request(AskInfo ask, CancellationToken ct = default)
        => Json.From<RequestResult>(await Post("request", new { exe = ask.Exe, path = ask.Path, name = ask.Name }, ct))!;

    public async Task<Snapshot> Redeem(string code, CancellationToken ct = default)
        => Json.From<Snapshot>(await Post("redeem", new { code }, ct))!;

    /// <summary>What the launcher shows besides the rules: the kid, chores and the family chat.</summary>
    public async Task<LauncherInfo> Launcher(CancellationToken ct = default)
        => Json.From<LauncherInfo>(await Post("launcher", new { }, ct))!;

    /// <summary>Something the kid did on the launcher (chore done, chat, colours, ask for time, an app or a website).</summary>
    public async Task<ActResult> Act(LauncherAction a, CancellationToken ct = default)
        => Json.From<ActResult>(await Post("launcher/act", a, ct))!;

    /// <summary>Checks the family's screen PIN (a grown-up leaving the launcher).</summary>
    public async Task<bool> CheckPin(string pin, CancellationToken ct = default)
    {
        try { return Json.From<ActResult>(await Post("pin", new { pin }, ct))!.Ok; }
        catch (WardenApiException e) when (e.Reached && (int?)e.Status is 400 or 401 or 403) { return false; }
    }

    /// <summary>Downloads a file from the server (or a full address) to a local path.</summary>
    public async Task Download(string url, string path, CancellationToken ct = default)
    {
        var u = url.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? url : url.TrimStart('/');
        using var r = await _http.GetAsync(u, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!r.IsSuccessStatusCode) throw new WardenApiException($"Download failed ({(int)r.StatusCode}).", r.StatusCode, true);
        await using var src = await r.Content.ReadAsStreamAsync(ct);
        await using var dst = File.Create(path);
        await src.CopyToAsync(dst, ct);
    }
}
