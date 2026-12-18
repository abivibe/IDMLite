namespace IDMLite.Core.Services;

public static class MediaUrl
{
    public static bool SharesOrigin(string? first, string? second) =>
        Uri.TryCreate(first, UriKind.Absolute, out var a) && Uri.TryCreate(second, UriKind.Absolute, out var b) &&
        a.Scheme is "http" or "https" && a.Scheme == b.Scheme && a.Host == b.Host && a.Port == b.Port;

    public static bool HasHost(string? url, params string[] domains) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" &&
        domains.Any(d => uri.Host.Equals(d, StringComparison.OrdinalIgnoreCase) ||
                         uri.Host.EndsWith("." + d, StringComparison.OrdinalIgnoreCase));

    private static int Kind(string? url) =>
        string.IsNullOrWhiteSpace(url) || url.Contains('\0') ? 0 : RustEngine.media_kind(url);

    public static bool IsSocialPage(string? url) => (Kind(url) & 255) != 0;
    public static bool IsSocialCdnUrl(string? url) => (Kind(url) >> 8) != 0;

    public static string RecoverSocialPageUrl(string url, string? referer)
    {
        if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(referer) ||
            url.Contains('\0') || referer.Contains('\0')) return url;
        return RustEngine.recover_page(url, referer) != 0 ? referer : url;
    }
}
