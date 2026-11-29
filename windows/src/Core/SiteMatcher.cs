namespace FamilyScreenWarden.Core;

public static class SiteMatcher
{
    public static string Normalize(string host)
    {
        var h = host.Trim().ToLowerInvariant().TrimEnd('.');
        if (h.StartsWith("www.")) h = h[4..];
        return h;
    }

    /// <summary>True when the host is allowed right now. An empty list allows nothing (block by default).</summary>
    public static bool IsAllowed(string host, IEnumerable<SiteRule> rules, TimeSpan timeOfDay)
    {
        var h = Normalize(host);
        if (h.Length == 0) return false;
        foreach (var r in rules)
        {
            var rh = Normalize(r.Host);
            if (rh.Length == 0) continue;
            if (h != rh && !h.EndsWith("." + rh)) continue;
            if (InWindow(r.From, r.To, timeOfDay)) return true;
        }
        return false;
    }

    /// <summary>
    /// Safe browsing's check (the same as the kid's phone and the server): the kid's sites are allowed; with "sites" nothing
    /// else; with a filtered or open web anything but the blocked hosts (subdomains too) and names with a blocked word.
    /// </summary>
    public static bool IsBlocked(string host, IEnumerable<SiteRule> rules, WebInfo? web, TimeSpan timeOfDay)
    {
        if (IsAllowed(host, rules, timeOfDay)) return false;
        if (web == null || (web.Mode != "filtered" && web.Mode != "open")) return true;
        var h = Normalize(host);
        if (h.Length == 0) return true;
        foreach (var b in web.Block)
        {
            var bh = Normalize(b);
            if (bh.Length > 0 && (h == bh || h.EndsWith("." + bh))) return true;
        }
        if (web.Words.Count == 0) return false;
        var words = new HashSet<string>(web.Words);
        return h.Split('.', '-').Any(words.Contains);
    }

    public static bool InWindow(string? from, string? to, TimeSpan t)
    {
        if (!TimeSpan.TryParse(from, out var f) || !TimeSpan.TryParse(to, out var e)) return true;
        return f <= e ? t >= f && t < e : t >= f || t < e;
    }

    /// <summary>"host:443", "http://host/path" or "host" to "host".</summary>
    public static string HostOf(string target)
    {
        var t = target.Trim();
        var i = t.IndexOf("://", StringComparison.Ordinal);
        if (i >= 0) t = t[(i + 3)..];
        var cut = t.IndexOfAny(new[] { '/', '?', '#' });
        if (cut >= 0) t = t[..cut];
        if (t.StartsWith("[")) { var close = t.IndexOf(']'); return close > 0 ? t[1..close] : t; }
        var colon = t.LastIndexOf(':');
        if (colon > 0 && t.IndexOf(':') == colon) t = t[..colon];
        return t;
    }
}
