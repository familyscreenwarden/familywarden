using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace FamilyScreenWarden.Ui;

/// <summary>
/// A window showing the launcher page (launcher/index.html, the repo's shared launcher/ folder, copied next to the
/// program at build time) in WebView2. Used twice: the full-screen launcher that
/// sits behind every other window (the kid's "desktop"), and the bar along the bottom that stays on top of everything
/// (the kid's "taskbar").
/// </summary>
internal sealed class LauncherForm : Form
{
    public const int BarHeight = 56;
    public readonly bool IsBar;
    private readonly WebView2 _web = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Theme.Bg };
    private bool _ready;
    private string? _pending;
    public event Action<string>? Message;

    public LauncherForm(bool bar)
    {
        IsBar = bar;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        BackColor = Theme.Bg;
        Text = bar ? "Family Screen Warden bar" : "Family Screen Warden";
        if (Theme.AppIcon() is { } icon) Icon = icon;
        TopMost = bar;
        Controls.Add(_web);
        Place();
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += (_, _) => { if (!IsDisposed) BeginInvoke(Place); };
        _ = Init();
    }

    // The bar never takes the keyboard away from the app the kid is using.
    protected override bool ShowWithoutActivation => IsBar;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= Win32.WS_EX_TOOLWINDOW; // not in Alt+Tab
            return cp;
        }
    }

    public void Place()
    {
        var s = (Screen.PrimaryScreen ?? Screen.AllScreens[0]).Bounds;
        Bounds = IsBar ? new Rectangle(s.Left, s.Bottom - BarHeight, s.Width, BarHeight) : new Rectangle(s.Left, s.Top, s.Width, s.Height - BarHeight);
    }

    private async Task Init()
    {
        try
        {
            var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FamilyScreenWarden", "WebView2");
            var env = await CoreWebView2Environment.CreateAsync(null, data);
            await _web.EnsureCoreWebView2Async(env);
            var core = _web.CoreWebView2;
            var page = Path.Combine(AppContext.BaseDirectory, "launcher");
            Directory.CreateDirectory(AppIndex.CacheDir);
            core.SetVirtualHostNameToFolderMapping("app.screenwarden", page, CoreWebView2HostResourceAccessKind.Allow);
            core.SetVirtualHostNameToFolderMapping("cache.screenwarden", AppIndex.CacheDir, CoreWebView2HostResourceAccessKind.Allow);
            var st = core.Settings;
            st.AreDevToolsEnabled = false;
            st.AreDefaultContextMenusEnabled = false;
            st.IsStatusBarEnabled = false;
            st.IsZoomControlEnabled = false;
            st.AreBrowserAcceleratorKeysEnabled = false;
            st.IsPasswordAutosaveEnabled = false;
            st.IsGeneralAutofillEnabled = false;
            // Only our own page: links never open inside the launcher.
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.NavigationStarting += (_, e) => { if (!e.Uri.StartsWith("https://app.screenwarden/", StringComparison.OrdinalIgnoreCase)) e.Cancel = true; };
            core.WebMessageReceived += (_, e) => { try { Message?.Invoke(e.WebMessageAsJson); } catch { } };
            core.NavigationCompleted += (_, _) => { _ready = true; if (_pending != null) { core.PostWebMessageAsJson(_pending); _pending = null; } };
            core.ProcessFailed += (_, _) => BeginInvoke(() => core.Reload());
            core.Navigate("https://app.screenwarden/index.html" + (IsBar ? "?bar" : ""));
        }
        catch (Exception e)
        {
            // No WebView2 runtime (very rare on Windows 10/11): say so instead of a blank screen.
            Controls.Clear();
            Controls.Add(new Label { Dock = DockStyle.Fill, ForeColor = Theme.Ink, BackColor = Theme.Bg, Font = Theme.Face(16), TextAlign = ContentAlignment.MiddleCenter, Text = "The launcher needs the Microsoft Edge WebView2 Runtime.\nAsk a grown-up to install it from microsoft.com/edge/webview2.\n\n" + e.Message });
        }
    }

    /// <summary>Sends a message to the page (state, answers). Kept until the page has loaded.</summary>
    public void Post(string json)
    {
        if (IsDisposed) return;
        if (!_ready || _web.CoreWebView2 == null) { _pending = json; return; }
        try { _web.CoreWebView2.PostWebMessageAsJson(json); } catch { }
    }
}
