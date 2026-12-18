using System.Net;
using System.Text.RegularExpressions;
using IDMLite.Core.Services;

namespace IDMLite.Core.Resolvers;

/// <summary>
/// Resolves popular file-hosting and cloud-sharing landing URLs (Dropbox, Pixeldrain, OneDrive,
/// SourceForge) into direct downloadable URLs while preserving original filenames.
/// </summary>
public class DirectHostResolver : ILinkResolver
{
    private static readonly HttpClient Http = new(new RustResolverHandler())
    {
        Timeout = TimeSpan.FromSeconds(15)
    };

    public string ServiceName => "Direct File Host Resolver";

    public bool CanResolve(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        return MediaUrl.HasHost(url, "dropbox.com", "pixeldrain.com", "1drv.ms", "onedrive.live.com", "sourceforge.net");
    }

    public async Task<ResolvedLinkResult> ResolveAsync(string url, CancellationToken cancellationToken = default)
    {
        var result = new ResolvedLinkResult { OriginalUrl = url, DirectUrl = url, IsSuccess = false };
        try
        {
            if (RustEngine.ResolveLink(url, false) is { } resolved)
            {
                result.DirectUrl = resolved;
                result.IsSuccess = true;
                return result;
            }

            if (MediaUrl.HasHost(url, "1drv.ms", "onedrive.live.com"))
            {
                string direct = await ResolveOneDriveAsync(url, cancellationToken).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(direct))
                {
                    result.DirectUrl = direct;
                    result.IsSuccess = true;
                    AppLogger.Info("RESOLVER", $"OneDrive URL resolved: {AppLogger.SanitizeUrl(url)} -> {AppLogger.SanitizeUrl(direct)}");
                    return result;
                }
            }

            if (MediaUrl.HasHost(url, "sourceforge.net") &&
                url.Contains("/files/", StringComparison.OrdinalIgnoreCase))
            {
                string direct = await ResolveSourceForgeAsync(url, cancellationToken).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(direct))
                {
                    result.DirectUrl = direct;
                    result.IsSuccess = true;
                    AppLogger.Info("RESOLVER", $"SourceForge URL resolved: {AppLogger.SanitizeUrl(url)} -> {AppLogger.SanitizeUrl(direct)}");
                    return result;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            AppLogger.Warn("RESOLVER", $"DirectHostResolver failed for {AppLogger.SanitizeUrl(url)}: {ex.Message}");
            result.ErrorMessage = ex.Message;
        }

        return result;
    }

    private static async Task<string> ResolveOneDriveAsync(string url, CancellationToken ct)
    {
        string target = url;
        if (MediaUrl.HasHost(url, "1drv.ms"))
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36");
            using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (resp.RequestMessage?.RequestUri != null)
            {
                target = resp.RequestMessage.RequestUri.ToString();
            }
        }

        if (MediaUrl.HasHost(target, "onedrive.live.com"))
        {
            var uri = new Uri(target);
            if (uri.AbsolutePath.Contains("/redir", StringComparison.OrdinalIgnoreCase))
            {
                var builder = new UriBuilder(uri)
                {
                    Path = uri.AbsolutePath.Replace("/redir", "/download", StringComparison.OrdinalIgnoreCase)
                };
                return builder.Uri.ToString();
            }
            var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
            query["download"] = "1";
            return new UriBuilder(uri) { Query = query.ToString() }.Uri.ToString();
        }
        return target;
    }

    private static async Task<string> ResolveSourceForgeAsync(string url, CancellationToken ct)
    {
        string normalized = url.TrimEnd('/');
        if (!normalized.EndsWith("/download", StringComparison.OrdinalIgnoreCase))
            normalized += "/download";

        using var req = new HttpRequestMessage(HttpMethod.Get, normalized);
        // SourceForge returns a direct 302 mirror redirect when User-Agent is a downloader (curl/Wget)
        req.Headers.UserAgent.ParseAdd("Wget/1.21.4");
        using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        string? finalUrl = resp.RequestMessage?.RequestUri?.ToString();
        if (!string.IsNullOrWhiteSpace(finalUrl) && !string.Equals(finalUrl, normalized, StringComparison.OrdinalIgnoreCase))
        {
            string? mediaType = resp.Content.Headers.ContentType?.MediaType;
            if (!string.Equals(mediaType, "text/html", StringComparison.OrdinalIgnoreCase))
            {
                return finalUrl;
            }
        }
        return normalized;
    }
}
