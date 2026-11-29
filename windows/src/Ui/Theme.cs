using System.Drawing;

namespace FamilyScreenWarden.Ui;

/// <summary>The Family Screen Warden colours for the native windows (the lock screen, corner messages, the timer, the
/// code box). The launcher and the setup wizard are web pages with the same tokens in their CSS.</summary>
internal static class Theme
{
    public static readonly Color Bg = Color.FromArgb(0x04, 0x06, 0x0f);
    public static readonly Color Card = Color.FromArgb(0x08, 0x0c, 0x22);
    public static readonly Color Line = Color.FromArgb(0x14, 0x1b, 0x3f);
    public static readonly Color Inset = Color.FromArgb(0x0e, 0x14, 0x33);
    public static readonly Color Ink = Color.FromArgb(0xee, 0xf1, 0xfb);
    public static readonly Color Muted = Color.FromArgb(0x8e, 0x9a, 0xc0);
    /// <summary>The main button colour (green, with dark green text).</summary>
    public static readonly Color Accent = Color.FromArgb(0x34, 0xd3, 0x99);
    public static readonly Color AccentInk = Color.FromArgb(0x06, 0x28, 0x1c);
    public static readonly Color Good = Color.FromArgb(0x34, 0xd3, 0x99);
    public static readonly Color Peri = Color.FromArgb(0x4f, 0x61, 0xb8);
    public static readonly Color Warn = Color.FromArgb(0xfb, 0xbf, 0x24);
    public static Font Face(float size, FontStyle style = FontStyle.Regular) => new("Segoe UI", size, style);

    /// <summary>The app's own icon (the green shield), for windows and the tray. Null when it can't be read.</summary>
    public static Icon? AppIcon()
    {
        try { return Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { return null; }
    }

    public static string Span(int seconds)
    {
        var m = (seconds + 59) / 60;
        if (m >= 60) return $"{m / 60} h {m % 60:00} min";
        return $"{Math.Max(m, 0)} min";
    }
}
