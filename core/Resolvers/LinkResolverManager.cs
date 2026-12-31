namespace IDMLite.Core.Resolvers;

public class LinkResolverManager
{
    private static readonly Lazy<LinkResolverManager> LazyInstance = new(() => new LinkResolverManager());
    public static LinkResolverManager Instance => LazyInstance.Value;

    private readonly List<ILinkResolver> _resolvers = new();
    private readonly Services.MediaProbeCache _probeCache = new();
    private readonly Services.MediaProbeCache _previewCache = new() { Budget = TimeSpan.FromSeconds(45) };

    public LinkResolverManager()
    {
        Register(new GoogleDriveResolver());
        Register(new MediaFireResolver());
        Register(new DirectHostResolver());
        Register(new InstagramResolver());
        Register(new TwitterResolver());
        Register(new YouTubeResolver());
        Register(new CustomPlayerResolver());
    }

    public void Register(ILinkResolver resolver)
    {
        _resolvers.Add(resolver);
    }

    public bool HasResolverFor(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        if (Services.RustEngineHelper.CanResolve(url)) return true;
        return _resolvers.Any(r => r.CanResolve(url));
    }

    public Task<ResolvedLinkResult> ResolveLinkAsync(string url, CancellationToken cancellationToken = default, string? cookies = null)
    {
        if (Services.MediaUrl.IsSocialPage(url) || _resolvers.Any(r => r is CustomPlayerResolver && r.CanResolve(url)))
            return _probeCache.GetAsync(url, cookies, ct => ResolveCoreAsync(url, ct, cookies), cancellationToken);
        return ResolveCoreAsync(url, cancellationToken, cookies);
    }

    public Task<ResolvedLinkResult> ResolveMediaPreviewAsync(string url, CancellationToken cancellationToken = default, string? cookies = null)
        => _previewCache.GetAsync(url, cookies, ct => ResolveCoreAsync(url, ct, cookies), cancellationToken);

    private async Task<ResolvedLinkResult> ResolveCoreAsync(string url, CancellationToken cancellationToken, string? cookies)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return new ResolvedLinkResult { OriginalUrl = url, DirectUrl = url, IsSuccess = false };
        }

        cancellationToken.ThrowIfCancellationRequested();
        bool isYouTube = Services.MediaUrl.HasHost(url, "youtube.com", "youtu.be");
        bool isInstagram = Services.MediaUrl.HasHost(url, "instagram.com");
        bool isTwitter = Services.MediaUrl.HasHost(url, "x.com", "twitter.com");

        // Resolve social pages as fast as possible while keeping the canonical page URL
        // so signed CDN URLs are refreshed cleanly at download time.
        if (Services.MediaUrl.IsSocialPage(url))
        {
            var fastRaceResult = await ResolveSocialFastAsync(url, isYouTube, isInstagram, isTwitter, cookies, cancellationToken).ConfigureAwait(false);
            if (fastRaceResult != null)
            {
                Services.AppLogger.Info("RESOLVER", $"Social fast resolve | Url='{Services.AppLogger.SanitizeUrl(url)}' | File='{fastRaceResult.SuggestedFileName}' | Size={fastRaceResult.FileSize ?? 0} | Streams={fastRaceResult.Streams.Count}");
                return fastRaceResult;
            }
        }

        var matchingResolvers = _resolvers.Where(r => r.CanResolve(url)).ToList();
        ResolvedLinkResult? lastFailedResult = null;

        foreach (var resolver in matchingResolvers)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var result = resolver is InstagramResolver igResolver
                    ? await igResolver.ResolveWithCookiesAsync(url, cookies, cancellationToken).ConfigureAwait(false)
                    : resolver is GoogleDriveResolver gdResolver
                        ? await gdResolver.ResolveWithCookiesAsync(url, cookies, cancellationToken).ConfigureAwait(false)
                        : await resolver.ResolveAsync(url, cancellationToken).ConfigureAwait(false);
                if (result != null && result.IsSuccess && !string.IsNullOrWhiteSpace(result.DirectUrl))
                {
                    if (isYouTube)
                    {
                        result.DirectUrl = url;
                    }
                    Services.AppLogger.Info("RESOLVER", $"{resolver.ServiceName} resolved | Url='{Services.AppLogger.SanitizeUrl(url)}' -> '{Services.AppLogger.SanitizeUrl(result.DirectUrl)}' | File='{result.SuggestedFileName}' | Size={result.FileSize ?? 0}");
                    return result;
                }
                if (result != null)
                {
                    Services.AppLogger.Warn("RESOLVER", $"{resolver.ServiceName} failed | Url='{Services.AppLogger.SanitizeUrl(url)}' | Error='{result.ErrorMessage}'");
                    lastFailedResult = result;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                Services.AppLogger.Warn("RESOLVER", $"{resolver.ServiceName} exception | Url='{Services.AppLogger.SanitizeUrl(url)}' | {ex.Message}");
                lastFailedResult = new ResolvedLinkResult
                {
                    OriginalUrl = url,
                    DirectUrl = url,
                    IsSuccess = false,
                    ErrorMessage = $"{resolver.ServiceName} çözümleme hatası: {ex.Message}"
                };
            }
        }

        if (lastFailedResult != null)
        {
            return lastFailedResult;
        }

        // Return unchanged if no special resolver
        return new ResolvedLinkResult
        {
            OriginalUrl = url,
            DirectUrl = url,
            IsSuccess = true
        };
    }

    private static readonly HttpClient FastProbeHttp = new(new RustResolverHandler())
    {
        Timeout = TimeSpan.FromSeconds(4)
    };

    private async Task<ResolvedLinkResult?> ResolveSocialFastAsync(
        string url, bool isYouTube, bool isInstagram, bool isTwitter, string? cookies, CancellationToken cancellationToken)
    {
        using var raceCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var tasks = new List<Task<ResolvedLinkResult?>>();

        if (isYouTube && Services.RustEngineHelper.IsAvailable)
        {
            using var probe = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            if (Services.YtDlpHelper.IsAvailable) probe.CancelAfter(TimeSpan.FromSeconds(5));
            var native = await ProbeYouTubeViaRustAsync(url, probe.Token).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (native is { IsSuccess: true })
                return NormalizeSocialResult(url, native);
        }

        if (isInstagram && _resolvers.OfType<InstagramResolver>().FirstOrDefault() is { } igResolver)
        {
            tasks.Add(ProbeInstagramFastAsync(igResolver, url, cookies, raceCts.Token));
        }

        if (isTwitter)
        {
            tasks.Add(TryResolveTwitterFastAsync(url, raceCts.Token));
        }

        if (Services.YtDlpHelper.IsAvailable)
        {
            tasks.Add(ResolveViaYtDlpAsync(url, cookies, cancellationToken));
        }

        if (tasks.Count == 0) return null;

        ResolvedLinkResult? bestWithoutSize = null;
        while (tasks.Count > 0)
        {
            var finished = await Task.WhenAny(tasks).ConfigureAwait(false);
            tasks.Remove(finished);
            try
            {
                var candidate = await finished.ConfigureAwait(false);
                if (candidate is { IsSuccess: true })
                {
                    if (candidate.FileSize > 0)
                    {
                        raceCts.Cancel();
                        return NormalizeSocialResult(url, candidate);
                    }
                    bestWithoutSize ??= candidate;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch { }
        }

        return bestWithoutSize != null ? NormalizeSocialResult(url, bestWithoutSize) : null;
    }

    private static ResolvedLinkResult NormalizeSocialResult(string pageUrl, ResolvedLinkResult result)
    {
        result.OriginalUrl = pageUrl;
        result.DirectUrl = pageUrl;
        foreach (var stream in result.Streams)
        {
            stream.Url = pageUrl;
        }
        return result;
    }

    private static async Task<ResolvedLinkResult?> ProbeYouTubeViaRustAsync(string url, CancellationToken ct)
    {
        try
        {
            var result = await Services.RustEngineHelper.ProbeAsync(url, ct).ConfigureAwait(false);
            if (result is { IsSuccess: true })
            {
                if (result.FileSize is not > 0)
                {
                    var video = result.Streams.FirstOrDefault(s => !s.IsAudioOnly && s.FileSize > 0);
                    if (video?.FileSize > 0) result.FileSize = video.FileSize;
                }
                return result;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch { }
        return null;
    }

    private static async Task<ResolvedLinkResult?> ProbeInstagramFastAsync(InstagramResolver igResolver, string url, string? cookies, CancellationToken ct)
    {
        try
        {
            var result = await igResolver.ResolveWithCookiesAsync(url, cookies, ct).ConfigureAwait(false);
            if (result is { IsSuccess: true, FileSize: > 0 })
            {
                return result;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch { }
        return null;
    }

    private static async Task<ResolvedLinkResult?> TryResolveTwitterFastAsync(string url, CancellationToken ct)
    {
        try
        {
            var matchStatus = System.Text.RegularExpressions.Regex.Match(url, @"status\/([0-9]+)");
            if (!matchStatus.Success) return null;

            string statusId = matchStatus.Groups[1].Value;
            using var req = new HttpRequestMessage(HttpMethod.Get, $"https://api.fxtwitter.com/i/status/{statusId}");
            req.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36");
            req.Headers.Accept.ParseAdd("application/json");
            using var resp = await FastProbeHttp.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;

            using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await System.Text.Json.JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
            if (!doc.RootElement.TryGetProperty("tweet", out var tweet)) return null;
            if (!tweet.TryGetProperty("media", out var media) ||
                !media.TryGetProperty("videos", out var videos) ||
                videos.ValueKind != System.Text.Json.JsonValueKind.Array ||
                videos.GetArrayLength() == 0)
                return null;

            var firstVideo = videos[0];
            string? videoUrl = firstVideo.TryGetProperty("url", out var urlProp) ? urlProp.GetString() : null;
            if (string.IsNullOrWhiteSpace(videoUrl)) return null;

            long? size = await MediaSizeProbe.ProbeUrlSizeAsync(videoUrl, ct, referer: url).ConfigureAwait(false);
            if (size is not > 0) return null;

            string text = tweet.TryGetProperty("text", out var tProp) ? tProp.GetString() ?? "" : "";
            string author = tweet.TryGetProperty("author", out var aProp) && aProp.TryGetProperty("name", out var nProp)
                ? nProp.GetString() ?? "" : "";
            if (text.Length > 70) text = text[..70].Trim();
            string rawTitle = !string.IsNullOrWhiteSpace(author) && !string.IsNullOrWhiteSpace(text)
                ? $"{author} - {text}"
                : !string.IsNullOrWhiteSpace(text) ? text : $"X_Video_{statusId}";
            string title = SegmentedDownloader.CleanFileName(rawTitle);
            if (string.IsNullOrWhiteSpace(title)) title = $"X_Video_{statusId}";

            int width = firstVideo.TryGetProperty("width", out var wProp) && wProp.TryGetInt32(out int w) ? w : 0;
            int height = firstVideo.TryGetProperty("height", out var hProp) && hProp.TryGetInt32(out int h) ? h : 0;
            string quality = width > 0 && height > 0 ? $"{width}x{height}" : "";

            var resolved = new ResolvedLinkResult
            {
                OriginalUrl = url,
                DirectUrl = url,
                SuggestedFileName = title + ".mp4",
                FileSize = size,
                IsSuccess = true
            };
            resolved.Streams.Add(new MediaStreamInfo
            {
                Url = url,
                Title = title,
                Format = "mp4",
                Quality = quality,
                SuggestedFileName = title + ".mp4",
                FileSize = size,
                FileSizeIsEstimated = false
            });
            resolved.Streams.Add(new MediaStreamInfo
            {
                Url = url,
                Title = title,
                Format = "mp3",
                IsAudioOnly = true,
                Quality = "HQ Audio",
                SuggestedFileName = title + ".mp3",
                FileSize = null,
                FileSizeIsEstimated = true
            });
            return resolved;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch { }
        return null;
    }

    private static async Task<ResolvedLinkResult?> ResolveViaYtDlpAsync(string url, string? cookies, CancellationToken cancellationToken)
    {
        var info = await Services.YtDlpHelper.GetMediaInfoAsync(url, cancellationToken, cookies).ConfigureAwait(false);
        if (info == null) return null;

        if (info.VideoSize is not > 0)
        {
            string? probeUrl = !string.IsNullOrWhiteSpace(info.DirectVideoUrl)
                ? info.DirectVideoUrl
                : info.Formats.LastOrDefault(format => !format.IsVideoOnly && !format.IsAudioOnly && !string.IsNullOrWhiteSpace(format.Url))?.Url
                  ?? info.Formats.LastOrDefault(format => !format.IsAudioOnly && !string.IsNullOrWhiteSpace(format.Url))?.Url;

            if (!string.IsNullOrWhiteSpace(probeUrl))
            {
                var size = await MediaSizeProbe.ProbeUrlSizeAsync(probeUrl, cancellationToken, referer: url).ConfigureAwait(false);
                if (size > 0)
                {
                    info.VideoSize = size;
                    info.VideoSizeIsEstimated = false;
                }
            }
        }

        string title = string.Concat(info.Title.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        if (title.Length > 160) title = title[..160];
        var resolved = new ResolvedLinkResult
        {
            OriginalUrl = url,
            DirectUrl = url,
            SuggestedFileName = title + ".mp4",
            FileSize = info.VideoSize,
            IsSuccess = true
        };
        resolved.Streams.Add(new MediaStreamInfo
        {
            Url = url,
            Title = title,
            Format = "mp4",
            Quality = info.VideoQuality,
            SuggestedFileName = title + ".mp4",
            FileSize = info.VideoSize,
            FileSizeIsEstimated = info.VideoSizeIsEstimated
        });
        resolved.Streams.Add(new MediaStreamInfo
        {
            Url = url,
            Title = title,
            Format = "mp3",
            IsAudioOnly = true,
            Quality = info.AudioQuality,
            SuggestedFileName = title + ".mp3",
            FileSize = info.AudioSize,
            FileSizeIsEstimated = true
        });
        return resolved;
    }
}
