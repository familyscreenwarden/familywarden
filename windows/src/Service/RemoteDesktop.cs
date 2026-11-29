using System.Diagnostics;
using FamilyScreenWarden.Core;

namespace FamilyScreenWarden.Service;

/// <summary>
/// Runs the bundled screen-sharing helper for one kid's PC while a parent has a remote-desktop session open, and keeps
/// track of whether one is live (for the quiet indicator). See windows/REMOTE.md.
///
/// The server advertises a session in the sync answer's <c>remote</c> field; <see cref="Apply"/> is called with it on
/// every sync. For a new SessionId we launch the helper in the kid's interactive session (where it can capture the
/// screen and inject input), handing it the relay URL, the single-use token and the mode exactly as REMOTE.md says.
/// The helper dials the relay itself; the session ends when either socket closes, which makes the helper exit, so we
/// simply watch the process and treat its exit as "session over". Only one helper runs per PC at a time, and it is
/// stopped when the kid signs out or the service stops.
///
/// This mirrors the design of Apex RMM's desktop helper, which the owner authorised reusing. The helper binary is
/// Apex's agent built for this purpose and renamed ScreenWardenRemoteHelper.exe; it takes the same
/// <c>desktop --url … --session … --token …</c> arguments.
/// </summary>
internal sealed class RemoteDesktop
{
    private readonly object _gate = new();
    private readonly string _windowsUser;
    private Process? _helper;
    private string? _sessionId;   // the session currently launched/running (the dedupe key from REMOTE.md)
    private int _helperSession = -1;

    public RemoteDesktop(string windowsUser) => _windowsUser = windowsUser;

    /// <summary>True while the helper is running: a parent is viewing or controlling the PC right now.</summary>
    public bool Active { get { lock (_gate) return _helper is { HasExited: false }; } }

    /// <summary>
    /// Acts on the <c>remote</c> field of a sync answer. <paramref name="remote"/> is null unless a parent has started
    /// a session; <paramref name="kidSession"/> is the kid's current Windows session (null when signed out).
    /// </summary>
    public void Apply(RemoteStart? remote, int? kidSession)
    {
        lock (_gate)
        {
            // Reap a helper that has exited (the session ended): forget the id so a new session can start.
            if (_helper is { HasExited: true }) Clear();

            if (remote == null || string.IsNullOrEmpty(remote.SessionId) || string.IsNullOrEmpty(remote.Url) || string.IsNullOrEmpty(remote.Token))
                return;
            // Ignore a session we are already handling (re-sent on every sync until the helper connects).
            if (_sessionId == remote.SessionId) return;
            // One helper per PC: never start a second while one is running.
            if (_helper is { HasExited: false }) return;
            if (kidSession is not { } session)
            {
                Log.Write($"Remote desktop: {_windowsUser} isn't signed in, so the screen can't be shared yet");
                return;
            }
            var exe = Paths.RemoteHelperExe;
            if (!File.Exists(exe)) { Log.Write("Remote desktop: the helper is missing: " + exe); return; }

            // The helper dials <url>?session=<id>&token=<token> itself; we only pass it these three (REMOTE.md §2).
            var args = $"desktop --url \"{remote.Url}\" --session \"{remote.SessionId}\" --token \"{remote.Token}\"";
            var pid = Sessions.LaunchInSession(session, exe, args);
            if (pid == 0) { Log.Write("Remote desktop: couldn't start the helper"); return; }
            try { _helper = Process.GetProcessById(pid); }
            catch { _helper = null; } // it may have exited at once (e.g. the relay refused the token)
            _sessionId = remote.SessionId;
            _helperSession = session;
            var mode = string.Equals(remote.Mode, "view", StringComparison.OrdinalIgnoreCase) ? "view" : "control";
            Log.Write($"Remote desktop: a parent connected to {_windowsUser}'s PC (session {session}, {mode})");
        }
    }

    /// <summary>Stops the helper if the kid's session is gone or has changed (sign-out, fast user switch).</summary>
    public void OnSession(int? kidSession)
    {
        lock (_gate)
        {
            if (_helper is { HasExited: false } && kidSession != _helperSession)
            {
                Log.Write($"Remote desktop: {_windowsUser} signed out; ending the session");
                Stop();
            }
        }
    }

    /// <summary>Ends any live session (service stopping, PC shutting down).</summary>
    public void Stop()
    {
        lock (_gate)
        {
            try { if (_helper is { HasExited: false }) _helper.Kill(true); } catch { /* it ended on its own */ }
            Clear();
        }
    }

    private void Clear()
    {
        _helper?.Dispose();
        _helper = null;
        _sessionId = null;
        _helperSession = -1;
    }
}
