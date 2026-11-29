namespace FamilyScreenWarden.Core;

/// <summary>
/// SafeSearch and YouTube Restricted Mode, the way schools do it: the kid's browser asks for www.google.com, and the
/// filter connects to Google's "forcesafesearch" address instead. The browser still talks to Google over its normal
/// encrypted connection (same certificate), so nothing is opened or changed, and it works in every browser.
/// Only used for the kid's own connections.
/// </summary>
public static class SafeSearch
{
    private const string GoogleSafe = "forcesafesearch.google.com";
    private const string BingSafe = "strict.bing.com";
    private const string YouTubeRestrict = "restrict.youtube.com";

    private static readonly string[] YouTubeHosts = { "www.youtube.com", "m.youtube.com", "youtube.com", "youtubei.googleapis.com", "youtube.googleapis.com", "www.youtube-nocookie.com" };

    /// <summary>Where to really connect for this host (the same host when nothing applies).</summary>
    public static string Upstream(string host, SafeSearchInfo? s)
    {
        if (s == null) return host;
        var h = host.Trim().ToLowerInvariant().TrimEnd('.');
        if (s.YouTube && YouTubeHosts.Contains(h)) return YouTubeRestrict;
        if (s.Search)
        {
            if (h is "www.bing.com" or "bing.com") return BingSafe;
            if (IsGoogleSearch(h)) return GoogleSafe;
        }
        return host;
    }

    /// <summary>www.google.com, google.com and the country sites (www.google.co.uk, www.google.com.au, …).</summary>
    public static bool IsGoogleSearch(string h)
    {
        if (h.StartsWith("www.")) h = h[4..];
        if (h == "google.com") return true;
        if (!h.StartsWith("google.")) return false;
        var rest = h["google.".Length..];
        // google.de, google.co.uk, google.com.au: one or two short labels, nothing else.
        var parts = rest.Split('.');
        return parts.Length is 1 or 2 && parts.All(p => p.Length is >= 2 and <= 3);
    }
}
