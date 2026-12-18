using System.Net;
using System.Text.RegularExpressions;

namespace IDMLite.Core.Resolvers;

public class MediaFireResolver : ILinkResolver
{
    public string ServiceName => "MediaFire";

    private static readonly Regex MediaFireUrlRegex = new(
        @"mediafire\.com/(?:file|download)/",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public bool CanResolve(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        return Services.MediaUrl.HasHost(url, "mediafire.com") &&
               Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
               (uri.Host.Equals("mediafire.com", StringComparison.OrdinalIgnoreCase) || uri.Host.Equals("www.mediafire.com", StringComparison.OrdinalIgnoreCase)) &&
               MediaFireUrlRegex.IsMatch(url);
    }

    public static string? ExtractDownloadUrl(string html) => RustEngine.ResolveLink(html, true);

    public async Task<ResolvedLinkResult> ResolveAsync(string url, CancellationToken cancellationToken = default)
    {
        using var client = new HttpClient(new RustResolverHandler()) { Timeout = TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) IDMLite/1.0");

        try
        {
            string html = await client.GetStringAsync(url, cancellationToken).ConfigureAwait(false);

            string? directUrl = ExtractDownloadUrl(html);

            if (!string.IsNullOrEmpty(directUrl))
            {
                string fileName = Path.GetFileName(new Uri(directUrl).LocalPath);
                return new ResolvedLinkResult
                {
                    OriginalUrl = url,
                    DirectUrl = directUrl,
                    SuggestedFileName = WebUtility.UrlDecode(fileName),
                    Headers = new Dictionary<string, string> { ["Referer"] = url },
                    IsSuccess = true
                };
            }

            return new ResolvedLinkResult
            {
                OriginalUrl = url,
                DirectUrl = url,
                IsSuccess = false,
                ErrorMessage = "MediaFire doğrudan indirme bağlantısı sayfada bulunamadı."
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            return new ResolvedLinkResult
            {
                OriginalUrl = url,
                DirectUrl = url,
                IsSuccess = false,
                ErrorMessage = $"MediaFire çözümleme hatası: {ex.Message}"
            };
        }
    }
}
