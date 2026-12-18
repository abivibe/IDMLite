using System.IO;
using System.Windows;
using System.Windows.Controls;
using IDMLite.Core;
using IDMLite.Core.Resolvers;
using IDMLite.Models;
using IDMLite.Services;
using Microsoft.Win32;

namespace IDMLite.Windows;

public partial class AddDownloadDialog : Window
{
    private readonly SettingsManager _settingsManager;
    private readonly DownloadRequest? _initialRequest;
    private CancellationTokenSource? _probeCts;
    private bool _closed;
    private string? _resolvedUrl;
    private string? _resolvedCookies;
    private List<MediaStreamInfo>? _probeStreams;
    private long _probedTotalBytes;
    private bool _mediaPreviewPending;
    private string? _lastSuggestedFileName;
    private bool _directoryWasEdited;
    private bool _probedSizeIsEstimated;
    private bool _directProbeSucceededWithoutSize;
    private readonly Func<string, CancellationToken, Task<ResolvedLinkResult>> _mediaPreviewResolver;
    private readonly System.ComponentModel.DependencyPropertyDescriptor _sizeDescriptor;

    public DownloadTask? CreatedTask { get; private set; }
    public string? TorrentUrl { get; private set; }
    public bool AutoStart { get; private set; }

    public AddDownloadDialog(SettingsManager settingsManager, DownloadRequest? initialRequest = null,
        Func<string, CancellationToken, Task<ResolvedLinkResult>>? mediaPreviewResolver = null)
    {
        InitializeComponent();
        _sizeDescriptor = System.ComponentModel.DependencyPropertyDescriptor.FromProperty(
            TextBlock.TextProperty, typeof(TextBlock));
        _sizeDescriptor.AddValueChanged(LblFileSize, FileSizeTextChanged);
        FileSizeTextChanged(this, EventArgs.Empty);
        Closed += (_, _) => { _closed = true; _probeCts?.Cancel(); _probeCts?.Dispose(); _probeCts = null; };
        Closed += (_, _) => _sizeDescriptor.RemoveValueChanged(LblFileSize, FileSizeTextChanged);
        _settingsManager = settingsManager;
        _initialRequest = initialRequest;
        _mediaPreviewResolver = mediaPreviewResolver ?? ((url, ct) => Task.Run(() =>
            LinkResolverManager.Instance.ResolveMediaPreviewAsync(url, ct, url == _initialRequest?.Url ? _initialRequest.Cookies : null), ct));

        TxtFileName.TextChanged += (_, _) =>
        {
            SelectDetectedCategory(TxtFileName.Text);
            UpdateDownloadButtonState();
        };
        TxtDirectory.TextChanged += (_, _) => _directoryWasEdited = true;
        CmbCategory.SelectedIndex = 0;

        if (initialRequest != null)
        {
            string effectiveInitialUrl = IDMLite.Core.Services.MediaUrl.RecoverSocialPageUrl(initialRequest.Url, initialRequest.Referer);
            bool recoveredToSocialPage = !string.Equals(effectiveInitialUrl, initialRequest.Url, StringComparison.OrdinalIgnoreCase);
            if (recoveredToSocialPage)
            {
                initialRequest.Url = effectiveInitialUrl;
                initialRequest.ResolvedStreamUrl = null;
                initialRequest.FileSize = null;
                if (!string.IsNullOrWhiteSpace(initialRequest.FileName) &&
                    initialRequest.FileName.StartsWith("Instagram_Video_", StringComparison.OrdinalIgnoreCase) &&
                    IDMLite.Core.Services.MediaUrl.HasHost(effectiveInitialUrl, "facebook.com", "fb.watch"))
                {
                    initialRequest.FileName = null;
                }
            }

            if (!string.IsNullOrEmpty(initialRequest.ResolvedStreamUrl))
            {
                _resolvedUrl = initialRequest.ResolvedStreamUrl;
            }
            if (!string.IsNullOrEmpty(initialRequest.FileName))
            {
                TxtFileName.Text = initialRequest.FileName;
            }

            if (!string.IsNullOrEmpty(initialRequest.Category) &&
                Enum.TryParse<DownloadCategory>(initialRequest.Category, true, out var cat) &&
                CategoryDetector.FromExtension(Path.GetExtension(TxtFileName.Text)) != DownloadCategory.Compressed)
            {
                SelectCategory(cat);
            }

            if (initialRequest.FileSize.HasValue && initialRequest.FileSize.Value > 0)
            {
                LblFileSize.Text = DownloadItemViewModel.FormatBytes(initialRequest.FileSize.Value);
            }
            TxtUrl.Text = initialRequest.Url;
        }
        else
        {
            // Auto-check clipboard for URLs!
            try
            {
                if (Clipboard.ContainsText())
                {
                    string clip = Clipboard.GetText().Trim();
                    if (Uri.TryCreate(clip, UriKind.Absolute, out var uri) && (uri.Scheme == "http" || uri.Scheme == "https" || TorrentSource.Matches(clip)))
                    {
                        TxtUrl.Text = clip;
                    }
                }
            }
            catch { }
        }

        UpdateDirectoryForSelectedCategory();
    }

    private void FileSizeTextChanged(object? sender, EventArgs e)
    {
        UpdateDownloadButtonState();
    }

    private void UpdateDownloadButtonState()
    {
        if (LblFileSize == null || BtnDownloadNow == null) return;
        string text = LblFileSize.Text.Trim();
        bool isTorrent = text == "BitTorrent";
        bool hasSize = System.Text.RegularExpressions.Regex.IsMatch(text,
            @"^≈?\s*\d+(?:[.,]\d+)?\s*(?:B|KB|MB|GB|TB)$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase) &&
            !System.Text.RegularExpressions.Regex.IsMatch(text, @"^≈?\s*0(?:[.,]0+)?\s*(?:B|KB|MB|GB|TB)$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        bool hasFileName = !string.IsNullOrWhiteSpace(TxtFileName?.Text);
        bool canDownload = AppLogic.can_submit(isTorrent ? 1 : 0, hasFileName ? 1 : 0,
            hasSize ? 1 : 0, _directProbeSucceededWithoutSize ? 1 : 0) != 0;
        BtnDownloadNow.IsEnabled = canDownload;
        if (BtnDownloadLater != null)
        {
            BtnDownloadLater.IsEnabled = canDownload;
        }
    }

    private void SelectCategory(DownloadCategory cat)
    {
        foreach (ComboBoxItem item in CmbCategory.Items)
        {
            if (item.Tag?.ToString() == cat.ToString())
            {
                CmbCategory.SelectedItem = item;
                break;
            }
        }
    }

    private DownloadCategory GetSelectedCategory()
    {
        if (CmbCategory.SelectedItem is ComboBoxItem item &&
            Enum.TryParse<DownloadCategory>(item.Tag?.ToString(), true, out var cat))
        {
            return cat;
        }
        return DownloadCategory.Other;
    }

    private void UpdateDirectoryForSelectedCategory()
    {
        if (!UsesAutomaticDirectory()) return;
        TxtDirectory.Text = _settingsManager.GetDirectoryForCategory(GetSelectedCategory());
        _directoryWasEdited = false;
    }

    private bool UsesAutomaticDirectory() => !_directoryWasEdited || string.IsNullOrWhiteSpace(TxtDirectory.Text);

    private void SelectDetectedCategory(string fileName)
    {
        var category = CategoryDetector.FromExtension(Path.GetExtension(fileName.Trim()));
        if (category is DownloadCategory.Compressed or DownloadCategory.Programs or DownloadCategory.Documents)
            SelectCategory(category);
    }

    private void CmbCategory_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_settingsManager != null && TxtDirectory != null)
        {
            UpdateDirectoryForSelectedCategory();
        }
    }

    private async void TxtUrl_TextChanged(object sender, TextChangedEventArgs e)
    {
        _probeCts?.Cancel();
        _probeCts?.Dispose();
        _probeCts = null;
        _resolvedUrl = null;
        _resolvedCookies = null;
        _probeStreams = null;
        _probedTotalBytes = 0;
        LblFileSize.Text = "-";
        _probedSizeIsEstimated = false;
        _directProbeSucceededWithoutSize = false;
        _mediaPreviewPending = false;
        _lastSuggestedFileName = null;
        PreviewNotice.Visibility = Visibility.Collapsed;
        PnlStreamSelection.Visibility = Visibility.Collapsed;
        LblFileSize.ToolTip = null;
        string url = TxtUrl.Text.Trim();
        if (TorrentSource.Matches(url)) { LblFileSize.Text = "BitTorrent"; return; }
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            LblFileSize.Text = "-";
            PnlStreamSelection.Visibility = Visibility.Collapsed;
            _probeStreams = null;
            _probedTotalBytes = 0;
            return;
        }

        var browserRequest = url == _initialRequest?.Url ? _initialRequest : null;
        if (string.IsNullOrWhiteSpace(TxtFileName.Text))
        {
            TxtFileName.Text = SegmentedDownloader.ExtractFileNameFromUrl(url);
            var cat = CategoryDetector.FromExtension(Path.GetExtension(TxtFileName.Text));
            SelectCategory(cat);
        }
        string initialProbeFileName = TxtFileName.Text;

        _probeCts = new CancellationTokenSource();
        var ct = _probeCts.Token;
        var activeProbe = _probeCts;
        bool isSocialPreview = IDMLite.Core.Services.MediaUrl.IsSocialPage(url) || CustomPlayerResolver.IsGenericVideoHost(url);
        _mediaPreviewPending = isSocialPreview;
        _probeCts.CancelAfter(TimeSpan.FromSeconds(isSocialPreview ? 50 : 8));

        var loc = LocalizationManager.Instance;
        ct.Register(() => Dispatcher.BeginInvoke(() => {
            if (_closed || !ReferenceEquals(_probeCts, activeProbe)) return;
            if (isSocialPreview)
            {
                _mediaPreviewPending = false;
                if (LblFileSize.Text == "—") LblFileSize.Text = loc.Get("Str_SizeUnavailable", "Size unavailable");
                SetPreviewNotice("Str_PreviewDeferred");
            }
            else if (LblFileSize.Text == loc.Get("Str_Determining", "Belirleniyor..."))
                LblFileSize.Text = loc.Get("Str_Unknown", "Bilinmiyor");
        }));
        if (url == browserRequest?.Url && browserRequest.FileSize > 0)
        {
            LblFileSize.Text = FormatPreviewSize(browserRequest.FileSize.Value, browserRequest.FileSizeIsEstimated);
        }
        else
        {
            LblFileSize.Text = isSocialPreview ? "—" : loc.Get("Str_Determining", "Belirleniyor...");
        }

        if (browserRequest?.Direct == true &&
            !string.IsNullOrWhiteSpace(browserRequest.FileName) && browserRequest.FileSize > 0 &&
            !IDMLite.Core.Services.MediaUrl.IsSocialPage(url))
        {
            _resolvedUrl = url;
            _resolvedCookies = browserRequest.Cookies;
            _probedTotalBytes = browserRequest.FileSize.Value;
            LblFileSize.Text = DownloadItemViewModel.FormatBytes(_probedTotalBytes);
            PnlStreamSelection.Visibility = Visibility.Collapsed;
            return;
        }

        // Show browser metadata immediately while the real preview resolves.
        if (isSocialPreview) SetPreviewNotice("Str_PreviewUpdating");
        if (IDMLite.Core.Services.MediaUrl.IsSocialPage(url))
        {
            _resolvedUrl = url;
            var hint = browserRequest;
            _resolvedCookies = hint?.Cookies;
            _probedTotalBytes = hint?.FileSize ?? 0;
            _probedSizeIsEstimated = hint?.FileSizeIsEstimated == true;
            string title = Path.GetFileNameWithoutExtension(TxtFileName.Text);
            _probeStreams = new() {
                new MediaStreamInfo { Url = url, SuggestedFileName = title + ".mp4", Title = title, Format = "mp4", Quality = "", FileSize = hint?.FileSize, FileSizeIsEstimated = _probedSizeIsEstimated },
                new MediaStreamInfo { Url = url, SuggestedFileName = title + ".mp3", Title = title, Format = "mp3", Quality = "", IsAudioOnly = true }
            };
            var cachedPreview = GetInitialPreview(url);
            if (cachedPreview != null)
            {
                _probeStreams = cachedPreview.Streams;
                _probedTotalBytes = cachedPreview.FileSize ?? _probedTotalBytes;
            }
            PnlStreamSelection.Visibility = Visibility.Visible;
            UpdateSelectedStreamUI();
        }

        // Fast parallel title resolution for YouTube (150ms) to update filename immediately
        if (!(url == browserRequest?.Url && !string.IsNullOrWhiteSpace(browserRequest.FileName)) &&
            IDMLite.Core.Services.MediaUrl.HasHost(url, "youtube.com", "youtu.be"))
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    using var hc = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(3) };
                    string oembedUrl = $"https://www.youtube.com/oembed?url={Uri.EscapeDataString(url)}&format=json";
                    using var resp = await hc.GetAsync(oembedUrl, ct).ConfigureAwait(false);
                    if (resp.IsSuccessStatusCode)
                    {
                        using var s = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                        using var doc = await System.Text.Json.JsonDocument.ParseAsync(s, cancellationToken: ct).ConfigureAwait(false);
                        if (doc.RootElement.TryGetProperty("title", out var titleProp))
                        {
                            string raw = titleProp.GetString() ?? "";
                            string clean = SegmentedDownloader.CleanFileName(raw);
                            if (!string.IsNullOrWhiteSpace(clean))
                            {
                                Dispatcher.Invoke(() =>
                                {
                                    if (!ct.IsCancellationRequested)
                                    {
                                        bool isGeneric = string.IsNullOrWhiteSpace(TxtFileName.Text) ||
                                                         TxtFileName.Text.StartsWith("watch", StringComparison.OrdinalIgnoreCase) ||
                                                         TxtFileName.Text.StartsWith("download", StringComparison.OrdinalIgnoreCase) ||
                                                         TxtFileName.Text.StartsWith("videoplayback", StringComparison.OrdinalIgnoreCase) ||
                                                         string.IsNullOrEmpty(Path.GetExtension(TxtFileName.Text));
                                        if (isGeneric)
                                        {
                                            TxtFileName.Text = $"{clean}.mp4";
                                            SelectCategory(DownloadCategory.Video);
                                        }
                                    }
                                });
                            }
                        }
                    }
                }
                catch { }
            }, ct);
        }

        // Note: Instagram title + direct stream resolution is now handled in parallel (~250ms) inside InstagramResolver with in-memory caching.

        // Fast parallel title resolution for X (Twitter)
        if (url.Contains("twitter.com", StringComparison.OrdinalIgnoreCase) || url.Contains("x.com", StringComparison.OrdinalIgnoreCase))
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    var matchStatus = System.Text.RegularExpressions.Regex.Match(url, @"status\/([0-9]+)");
                    if (matchStatus.Success)
                    {
                        string statusId = matchStatus.Groups[1].Value;
                        using var hc = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(4) };
                        hc.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36");
                        hc.DefaultRequestHeaders.Accept.ParseAdd("application/json");
                        string apiUrl = $"https://api.fxtwitter.com/i/status/{statusId}";
                        var resp = await hc.GetAsync(apiUrl, ct).ConfigureAwait(false);
                        if (resp.IsSuccessStatusCode)
                        {
                            using var s = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                            using var doc = await System.Text.Json.JsonDocument.ParseAsync(s, cancellationToken: ct).ConfigureAwait(false);
                            if (doc.RootElement.TryGetProperty("tweet", out var tweet))
                            {
                                string text = tweet.TryGetProperty("text", out var tProp) ? tProp.GetString() ?? "" : "";
                                string author = "";
                                if (tweet.TryGetProperty("author", out var authorProp) && authorProp.TryGetProperty("name", out var nameProp))
                                {
                                    author = nameProp.GetString() ?? "";
                                }
                                if (!string.IsNullOrWhiteSpace(text))
                                {
                                    if (text.Length > 70) text = text.Substring(0, 70).Trim();
                                    string resolved = !string.IsNullOrWhiteSpace(author) ? $"{author} - {text}" : text;
                                    string safe = SegmentedDownloader.CleanFileName(resolved);
                                    Dispatcher.Invoke(() =>
                                    {
                                        if (!ct.IsCancellationRequested)
                                        {
                                            bool isGeneric = string.IsNullOrWhiteSpace(TxtFileName.Text) ||
                                                             TxtFileName.Text.StartsWith("status", StringComparison.OrdinalIgnoreCase) ||
                                                             TxtFileName.Text.StartsWith("X_Video", StringComparison.OrdinalIgnoreCase) ||
                                                             TxtFileName.Text.StartsWith("download", StringComparison.OrdinalIgnoreCase);
                                            if (isGeneric)
                                            {
                                                TxtFileName.Text = $"{safe}.mp4";
                                                SelectCategory(DownloadCategory.Video);
                                            }
                                        }
                                    });
                                }
                            }
                        }
                    }
                }
                catch { }
            }, ct);
        }

        // Fast parallel title resolution for all OTHER generic web media players
        if (!UniversalVideoDownloader.IsSocialPlatformUrl(url))
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    string pageToScrape = !string.IsNullOrWhiteSpace(browserRequest?.Referer) && browserRequest.Referer.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                        ? browserRequest.Referer
                        : url;
                    var (scrapedTitle, _) = await CustomPlayerResolver.TryScrapePageMetadataAsync(pageToScrape, ct).ConfigureAwait(false);
                    if (!string.IsNullOrWhiteSpace(scrapedTitle))
                    {
                        string safe = CustomPlayerResolver.CleanFileName(scrapedTitle);
                        if (!string.IsNullOrWhiteSpace(safe))
                        {
                            Dispatcher.Invoke(() =>
                            {
                                if (!ct.IsCancellationRequested)
                                {
                                    string curNoExt = Path.GetFileNameWithoutExtension(TxtFileName.Text);
                                    bool isGeneric = string.IsNullOrWhiteSpace(TxtFileName.Text) ||
                                                     CustomPlayerResolver.IsGenericPlaylistFileName(curNoExt) ||
                                                     curNoExt.StartsWith("HLS_Video_", StringComparison.OrdinalIgnoreCase) ||
                                                     curNoExt.StartsWith("Web_Media_", StringComparison.OrdinalIgnoreCase) ||
                                                     curNoExt.StartsWith("download_", StringComparison.OrdinalIgnoreCase);
                                    if (isGeneric)
                                    {
                                        TxtFileName.Text = $"{safe}.mp4";
                                        SelectCategory(DownloadCategory.Video);
                                    }
                                }
                            });
                        }
                    }
                }
                catch { }
            }, ct);
        }

        if (isSocialPreview)
        {
            string suggestedName = TxtFileName.Text;
            try
            {
                var preview = await _mediaPreviewResolver(url, ct);
                if (_closed || ct.IsCancellationRequested || !ReferenceEquals(_probeCts, activeProbe)) return;
                _mediaPreviewPending = false;
                if (preview.IsSuccess)
                {
                    _resolvedUrl = url;
                    _resolvedCookies = preview.Cookies ?? browserRequest?.Cookies;
                    if (preview.FileSize > 0)
                    {
                        _probedTotalBytes = preview.FileSize.Value;
                        _probedSizeIsEstimated = preview.Streams.FirstOrDefault(stream => !stream.IsAudioOnly)?.FileSizeIsEstimated ?? true;
                    }
                    if (preview.Streams.Count > 0)
                    {
                        _probeStreams = preview.Streams;
                        PnlStreamSelection.Visibility = Visibility.Visible;
                        UpdateSelectedStreamUI(updateFileName: TxtFileName.Text == suggestedName || TxtFileName.Text == _lastSuggestedFileName);
                    }
                    else
                    {
                        if (TxtFileName.Text == suggestedName && !string.IsNullOrWhiteSpace(preview.SuggestedFileName))
                            TxtFileName.Text = preview.SuggestedFileName;
                        LblFileSize.Text = _probedTotalBytes > 0 ? FormatPreviewSize(_probedTotalBytes, _probedSizeIsEstimated)
                            : loc.Get("Str_SizeUnavailable", "Size unavailable");
                    }
                    PreviewNotice.Visibility = Visibility.Collapsed;
                }
                else
                {
                    SetPreviewNotice("Str_PreviewDeferred");
                    if (LblFileSize.Text == "—") LblFileSize.Text = loc.Get("Str_SizeUnavailable", "Size unavailable");
                    LblFileSize.ToolTip = preview.ErrorMessage;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch
            {
                if (!_closed && !ct.IsCancellationRequested && ReferenceEquals(_probeCts, activeProbe))
                {
                    if (LblFileSize.Text == "—") LblFileSize.Text = loc.Get("Str_SizeUnavailable", "Size unavailable");
                    SetPreviewNotice("Str_PreviewDeferred");
                }
            }
            finally
            {
                if (ReferenceEquals(_probeCts, activeProbe)) _mediaPreviewPending = false;
            }
            return;
        }

        bool isDirectGoogleDrive = browserRequest != null && browserRequest.Direct &&
                                   (url.Contains("takeout-download", StringComparison.OrdinalIgnoreCase) ||
                                    url.Contains("usercontent.google.com", StringComparison.OrdinalIgnoreCase) ||
                                    url.Contains("googleusercontent.com", StringComparison.OrdinalIgnoreCase));

        if (isDirectGoogleDrive && url == browserRequest?.Url && browserRequest.FileSize > 0)
        {
            _resolvedUrl = url;
            _resolvedCookies = browserRequest.Cookies;
            _probedTotalBytes = browserRequest.FileSize.Value;
            LblFileSize.Text = DownloadItemViewModel.FormatBytes(browserRequest.FileSize.Value);
            PnlStreamSelection.Visibility = Visibility.Collapsed;
            if (!string.IsNullOrWhiteSpace(browserRequest.FileName))
            {
                TxtFileName.Text = browserRequest.FileName;
                var cat = CategoryDetector.FromExtension(Path.GetExtension(browserRequest.FileName));
                SelectCategory(cat);
            }
            return;
        }

        // Fast path for direct video streams passed from the browser extension (Instagram, TikTok, Twitter, generic)
        bool hasDirectExtensionStream = browserRequest != null &&
                                        !string.IsNullOrWhiteSpace(browserRequest.ResolvedStreamUrl) &&
                                        browserRequest.ResolvedStreamUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase) &&
                                        url == browserRequest.Url;

        if (hasDirectExtensionStream)
        {
            _resolvedUrl = browserRequest!.ResolvedStreamUrl;
            _resolvedCookies = browserRequest.Cookies;
            PnlStreamSelection.Visibility = Visibility.Collapsed;

            if (!string.IsNullOrWhiteSpace(browserRequest.FileName))
            {
                TxtFileName.Text = browserRequest.FileName;
                var cat = CategoryDetector.FromExtension(Path.GetExtension(browserRequest.FileName));
                SelectCategory(cat);
            }

            if (browserRequest.FileSize.HasValue && browserRequest.FileSize.Value > 0)
            {
                _probedTotalBytes = browserRequest.FileSize.Value;
                LblFileSize.Text = DownloadItemViewModel.FormatBytes(_probedTotalBytes);
                return;
            }

            // Fast parallel probe on the direct CDN stream URL (750ms timeout)
            _ = Task.Run(async () =>
            {
                try
                {
                    using var sizeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    sizeCts.CancelAfter(TimeSpan.FromMilliseconds(750));
                    long? probedSize = await MediaSizeProbe.ProbeUrlSizeAsync(_resolvedUrl!, sizeCts.Token).ConfigureAwait(false);
                    if (probedSize.HasValue && probedSize.Value > 0)
                    {
                        Dispatcher.Invoke(() =>
                        {
                            if (!ct.IsCancellationRequested)
                            {
                                _probedTotalBytes = probedSize.Value;
                                LblFileSize.Text = DownloadItemViewModel.FormatBytes(probedSize.Value);
                            }
                        });
                    }
                    else
                    {
                        Dispatcher.Invoke(() =>
                        {
                            if (!ct.IsCancellationRequested && LblFileSize.Text == loc.Get("Str_Determining", "Belirleniyor..."))
                            {
                                LblFileSize.Text = loc.Get("Str_Unknown", "Bilinmiyor");
                            }
                        });
                    }
                }
                catch
                {
                    Dispatcher.Invoke(() =>
                    {
                        if (!ct.IsCancellationRequested && LblFileSize.Text == loc.Get("Str_Determining", "Belirleniyor..."))
                        {
                            LblFileSize.Text = loc.Get("Str_Unknown", "Bilinmiyor");
                        }
                    });
                }
            }, ct);

            return;
        }

        try
        {
            using var downloader = new SegmentedDownloader(url, Path.Combine(Path.GetTempPath(), "dummy"));
            if (browserRequest != null)
            {
                downloader.Referer = browserRequest.Referer;
                downloader.UserAgent = browserRequest.UserAgent;
                downloader.Cookies = browserRequest.Cookies;
                downloader.SkipResolver = browserRequest.Direct;
                if (browserRequest.FileSize.HasValue && browserRequest.FileSize.Value > 0)
                {
                    downloader.TotalBytes = browserRequest.FileSize.Value;
                }
            }

            await downloader.ProbeAsync(ct);

            if (!ct.IsCancellationRequested)
            {
                if (url.Contains("youtube.com", StringComparison.OrdinalIgnoreCase) ||
                    url.Contains("youtu.be", StringComparison.OrdinalIgnoreCase))
                {
                    _resolvedUrl = url;
                }
                else if (!string.IsNullOrEmpty(browserRequest?.ResolvedStreamUrl) &&
                         (url.Contains("instagram.com", StringComparison.OrdinalIgnoreCase) ||
                          url.Contains("tiktok.com", StringComparison.OrdinalIgnoreCase) ||
                          url.Contains("twitter.com", StringComparison.OrdinalIgnoreCase) ||
                          url.Contains("x.com", StringComparison.OrdinalIgnoreCase)))
                {
                    _resolvedUrl = browserRequest.ResolvedStreamUrl;
                }
                else if (downloader.Url != url && !string.IsNullOrEmpty(downloader.Url))
                {
                    _resolvedUrl = downloader.Url;
                }
                else
                {
                    _resolvedUrl = downloader.Url;
                }
                _resolvedCookies = downloader.Cookies ?? browserRequest?.Cookies;
                _probeStreams = downloader.ResolvedStreams;
                _probedTotalBytes = downloader.TotalBytes;

                if (_probeStreams != null && _probeStreams.Count > 1)
                {
                    PnlStreamSelection.Visibility = Visibility.Visible;
                    UpdateSelectedStreamUI();
                }
                else
                {
                    PnlStreamSelection.Visibility = Visibility.Collapsed;
                    long finalSize = downloader.TotalBytes;
                    if (finalSize <= 0 && browserRequest?.FileSize.HasValue == true && browserRequest.FileSize.Value > 0)
                    {
                        finalSize = browserRequest.FileSize.Value;
                    }
                    if (finalSize <= 0 && !string.IsNullOrWhiteSpace(browserRequest?.ResolvedStreamUrl) &&
                        !string.Equals(browserRequest.ResolvedStreamUrl, downloader.Url, StringComparison.OrdinalIgnoreCase))
                    {
                        try
                        {
                            using var streamProbe = new SegmentedDownloader(browserRequest.ResolvedStreamUrl, Path.Combine(Path.GetTempPath(), "dummy"), 1)
                            {
                                Referer = browserRequest?.Referer,
                                UserAgent = browserRequest?.UserAgent,
                                Cookies = IDMLite.Core.Services.MediaUrl.SharesOrigin(url, browserRequest?.ResolvedStreamUrl) ? _resolvedCookies : null,
                                SkipResolver = true
                            };
                            await streamProbe.ProbeAsync(ct);
                            if (streamProbe.TotalBytes > 0)
                            {
                                finalSize = streamProbe.TotalBytes;
                                _probedTotalBytes = finalSize;
                            }
                        }
                        catch { }
                    }

                    if (finalSize > 0)
                    {
                        _directProbeSucceededWithoutSize = false;
                        LblFileSize.Text = FormatPreviewSize(finalSize, _probeStreams?.FirstOrDefault()?.FileSizeIsEstimated == true);
                    }
                    else
                    {
                        _directProbeSucceededWithoutSize = downloader.ProbeSucceeded;
                        LblFileSize.Text = loc.Get("Str_Unknown", "Bilinmiyor");
                        UpdateDownloadButtonState();
                    }

                    if (!string.IsNullOrWhiteSpace(downloader.SuggestedFileName))
                    {
                        bool isAuthoritativeInstagramTitle = url.Contains("instagram.com", StringComparison.OrdinalIgnoreCase) &&
                                                             !downloader.SuggestedFileName.StartsWith("Instagram_Video_", StringComparison.OrdinalIgnoreCase) &&
                                                             !downloader.SuggestedFileName.Equals("Instagram Video.mp4", StringComparison.OrdinalIgnoreCase);

                        bool isGenericName = string.IsNullOrWhiteSpace(TxtFileName.Text) ||
                                             TxtFileName.Text.StartsWith("download_", StringComparison.OrdinalIgnoreCase) ||
                                             TxtFileName.Text.StartsWith("Instagram_Video", StringComparison.OrdinalIgnoreCase) ||
                                             TxtFileName.Text.Equals("Instagram Video.mp4", StringComparison.OrdinalIgnoreCase) ||
                                             TxtFileName.Text.Equals("Media.mp4", StringComparison.OrdinalIgnoreCase) ||
                                             TxtFileName.Text.Equals("view", StringComparison.OrdinalIgnoreCase) ||
                                             TxtFileName.Text.EndsWith(".bin", StringComparison.OrdinalIgnoreCase) ||
                                             SegmentedDownloader.IsGenericEndpointFileName(TxtFileName.Text) ||
                                             string.IsNullOrEmpty(Path.GetExtension(TxtFileName.Text));

                        bool isAuthoritativeServerName = TxtFileName.Text == initialProbeFileName &&
                                                         downloader.HasAuthoritativeFileName;
                        bool isServerDocumentOrProgramOrArchive = TxtFileName.Text == initialProbeFileName &&
                            CategoryDetector.FromExtension(Path.GetExtension(downloader.SuggestedFileName)) is
                                DownloadCategory.Compressed or DownloadCategory.Programs or DownloadCategory.Documents;
                        if (isGenericName || isAuthoritativeInstagramTitle || isAuthoritativeServerName || isServerDocumentOrProgramOrArchive)
                        {
                            string safeName = downloader.SuggestedFileName;
                            if (safeName.EndsWith(".ts", StringComparison.OrdinalIgnoreCase))
                            {
                                safeName = Path.ChangeExtension(safeName, ".mp4");
                            }
                            TxtFileName.Text = safeName;
                            var cat = CategoryDetector.FromExtension(Path.GetExtension(safeName));
                            SelectCategory(cat);
                        }
                    }
                }
            }
        }
        catch (Exception probeEx)
        {
            if (!ct.IsCancellationRequested)
            {
                IDMLite.Core.Services.AppLogger.Warn("UI", $"AddDownloadDialog probe error | Url='{IDMLite.Core.Services.AppLogger.SanitizeUrl(url)}' | {probeEx.Message}");
                if (browserRequest?.FileSize.HasValue == true && browserRequest.FileSize.Value > 0)
                {
                    LblFileSize.Text = DownloadItemViewModel.FormatBytes(browserRequest.FileSize.Value);
                }
                else
                {
                    LblFileSize.Text = loc.Get("Str_Unknown", "Bilinmiyor");
                }
            }
        }
    }

    private void RbStream_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || _probeStreams == null) return;
        UpdateSelectedStreamUI();
    }

    private void UpdateSelectedStreamUI(bool updateFileName = true)
    {
        if (_probeStreams == null || _probeStreams.Count == 0) return;

        bool isAudio = RbStreamAudio.IsChecked == true;
        MediaStreamInfo? stream = isAudio
            ? _probeStreams.FirstOrDefault(s => s.IsAudioOnly) ?? _probeStreams.LastOrDefault()
            : _probeStreams.FirstOrDefault(s => !s.IsAudioOnly) ?? _probeStreams.FirstOrDefault();

        if (stream != null)
        {
            string currentUrl = TxtUrl.Text.Trim();
            if (currentUrl.Contains("youtube.com", StringComparison.OrdinalIgnoreCase) ||
                currentUrl.Contains("youtu.be", StringComparison.OrdinalIgnoreCase))
            {
                _resolvedUrl = currentUrl;
            }
            else
            {
                _resolvedUrl = stream.Url;
            }
            if (updateFileName && !string.IsNullOrWhiteSpace(stream.SuggestedFileName))
            {
                string fn = stream.SuggestedFileName;
                if (fn.EndsWith(".ts", StringComparison.OrdinalIgnoreCase))
                {
                    fn = Path.ChangeExtension(fn, ".mp4");
                }
                TxtFileName.Text = fn;
            }
            else if (updateFileName)
            {
                string ext = isAudio ? ".mp3" : ".mp4";
                string current = Path.GetFileNameWithoutExtension(TxtFileName.Text);
                TxtFileName.Text = $"{current}{ext}";
            }
            if (updateFileName) _lastSuggestedFileName = TxtFileName.Text;

            SelectCategory(isAudio ? DownloadCategory.Music : DownloadCategory.Video);

            long? size = stream.FileSize;
            if (!isAudio && (!size.HasValue || size.Value <= 0) && _probedTotalBytes > 0)
            {
                size = _probedTotalBytes;
            }
            if (!isAudio && (!size.HasValue || size.Value <= 0) && currentUrl == _initialRequest?.Url && _initialRequest.FileSize > 0)
            {
                size = _initialRequest.FileSize;
            }

            if (size.HasValue && size.Value > 0)
            {
                LblFileSize.Text = FormatPreviewSize(size.Value, stream.FileSizeIsEstimated || (!stream.FileSize.HasValue && _probedSizeIsEstimated));
            }
            else
            {
                LblFileSize.Text = _mediaPreviewPending
                    ? "—"
                    : LocalizationManager.Instance.Get("Str_SizeUnavailable", "Size unavailable");
            }
        }
        var loc = LocalizationManager.Instance;
        var video = _probeStreams.FirstOrDefault(s => !s.IsAudioOnly);
        var audio = _probeStreams.FirstOrDefault(s => s.IsAudioOnly);
        RbStreamVideo.Content = loc.Get("Str_VideoFormat", "Video") + (string.IsNullOrWhiteSpace(video?.Quality) ? "" : $" ({video.Quality})");
        RbStreamAudio.Content = loc.Get("Str_AudioFormat", "Audio") + (string.IsNullOrWhiteSpace(audio?.Quality) ? "" : $" ({audio.Quality})");
    }

    private void SetPreviewNotice(string key)
    {
        LblPreviewStatus.Text = LocalizationManager.Instance.Get(key);
        PreviewNotice.Visibility = Visibility.Visible;
    }

    private static string FormatPreviewSize(long size, bool estimated) => (estimated ? "≈ " : "") + DownloadItemViewModel.FormatBytes(size);

    private ResolvedLinkResult? GetInitialPreview(string url)
    {
        var preview = _initialRequest?.Preview;
        var age = DateTime.UtcNow - (_initialRequest?.PreviewCachedAtUtc.ToUniversalTime() ?? DateTime.MinValue);
        if (preview?.IsSuccess != true || preview.OriginalUrl != url || age < TimeSpan.FromSeconds(-5) || age > TimeSpan.FromMinutes(3) ||
            preview.Streams.Count == 0 || preview.Streams.Count > 32) return null;
        return new ResolvedLinkResult {
            OriginalUrl = url, DirectUrl = url, FileSize = preview.FileSize,
            Streams = preview.Streams.Select(stream => new MediaStreamInfo {
                Url = url, Title = stream.Title, Format = stream.IsAudioOnly ? "mp3" : "mp4",
                SuggestedFileName = SegmentedDownloader.CleanFileName(stream.SuggestedFileName ?? stream.Title),
                Quality = stream.Quality.Length > 64 ? stream.Quality[..64] : stream.Quality,
                IsAudioOnly = stream.IsAudioOnly, FileSize = stream.FileSize, FileSizeIsEstimated = stream.FileSizeIsEstimated
            }).ToList()
        };
    }

    private void BtnBrowse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = LocalizationManager.Instance.Get("Str_SaveDirectory", "İndirme Klasörünü Seçin"),
            InitialDirectory = Directory.Exists(TxtDirectory.Text) ? TxtDirectory.Text : _settingsManager.Current.DefaultDownloadDirectory
        };

        if (dialog.ShowDialog() == true)
        {
            TxtDirectory.Text = dialog.FolderName;
            _directoryWasEdited = true;
        }
    }

    private void BtnDownloadNow_Click(object sender, RoutedEventArgs e)
    {
        if (ValidateAndCreateTask())
        {
            AutoStart = true;
            DialogResult = true;
            Close();
        }
    }

    private void BtnDownloadLater_Click(object sender, RoutedEventArgs e)
    {
        if (ValidateAndCreateTask())
        {
            AutoStart = false;
            DialogResult = true;
            Close();
        }
    }

    private bool ValidateAndCreateTask()
    {
        string url = TxtUrl.Text.Trim();
        if (TorrentSource.Matches(url, TxtFileName.Text))
        {
            TorrentUrl = url;
            return true;
        }
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https"))
        {
            MessageBox.Show(
                LocalizationManager.Instance.Get("Str_InvalidUrl", "Lütfen geçerli bir indirme URL'si girin."),
                "IDMLite",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            TxtUrl.Focus();
            return false;
        }

        var browserRequest = url == _initialRequest?.Url ? _initialRequest : null;
        string fileName = SegmentedDownloader.CleanFileName(TxtFileName.Text);
        if (string.IsNullOrWhiteSpace(fileName))
        {
            fileName = SegmentedDownloader.ExtractFileNameFromUrl(url);
        }
        if (fileName.EndsWith(".ts", StringComparison.OrdinalIgnoreCase))
        {
            fileName = Path.ChangeExtension(fileName, ".mp4");
        }

        SelectDetectedCategory(fileName);
        string dir = TxtDirectory.Text.Trim();
        if (string.IsNullOrWhiteSpace(dir))
        {
            dir = _settingsManager.GetDirectoryForCategory(GetSelectedCategory());
        }

        long finalTaskSize = 0;
        if (LblFileSize.Text != "-" && LblFileSize.Text != LocalizationManager.Instance.Get("Str_Unknown", "Bilinmiyor"))
        {
            if (_probeStreams != null)
            {
                bool isAudio = RbStreamAudio.IsChecked == true;
                var stream = isAudio
                    ? _probeStreams.FirstOrDefault(s => s.IsAudioOnly) ?? _probeStreams.LastOrDefault()
                    : _probeStreams.FirstOrDefault(s => !s.IsAudioOnly) ?? _probeStreams.FirstOrDefault();
                if (stream?.FileSize.HasValue == true && stream.FileSize.Value > 0)
                {
                    finalTaskSize = stream.FileSize.Value;
                }
            }
            if (finalTaskSize <= 0 && _probedTotalBytes > 0)
            {
                finalTaskSize = _probedTotalBytes;
            }
            if (finalTaskSize <= 0 && browserRequest?.FileSize.HasValue == true && browserRequest.FileSize.Value > 0)
            {
                finalTaskSize = browserRequest.FileSize.Value;
            }
        }

        var selectedCat = GetSelectedCategory();
        bool isVideo = selectedCat == DownloadCategory.Video ||
                       CategoryDetector.FromExtension(Path.GetExtension(fileName)) == DownloadCategory.Video ||
                       fileName.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) ||
                       fileName.EndsWith(".webm", StringComparison.OrdinalIgnoreCase) ||
                       fileName.EndsWith(".mkv", StringComparison.OrdinalIgnoreCase) ||
                       fileName.EndsWith(".ts", StringComparison.OrdinalIgnoreCase) ||
                       fileName.EndsWith(".flv", StringComparison.OrdinalIgnoreCase) ||
                       fileName.EndsWith(".mov", StringComparison.OrdinalIgnoreCase) ||
                       fileName.EndsWith(".avi", StringComparison.OrdinalIgnoreCase) ||
                       fileName.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase);

        if (isVideo)
        {
            selectedCat = DownloadCategory.Video;
            fileName = UniversalVideoDownloader.EnsureMp4Extension(fileName);
        }

        int connCount = _settingsManager.Current.MaxConnectionsPerDownload;

        string finalUrl = !string.IsNullOrWhiteSpace(_resolvedUrl) ? _resolvedUrl : url;
        if (IDMLite.Core.Services.MediaUrl.IsSocialPage(url))
        {
            finalUrl = url;
        }
        else
        {
            finalUrl = IDMLite.Core.Services.MediaUrl.RecoverSocialPageUrl(finalUrl, browserRequest?.Referer);
        }

        CreatedTask = new DownloadTask
        {
            Url = finalUrl,
            FallbackStreamUrl = browserRequest?.ResolvedStreamUrl,
            FileName = fileName,
            SaveDirectory = dir,
            Category = selectedCat,
            ResolveArchiveDestination = UsesAutomaticDirectory() &&
                selectedCat == DownloadCategory.Other &&
                CategoryDetector.FromExtension(Path.GetExtension(fileName)) == DownloadCategory.Other,
            TotalSize = finalTaskSize,
            Cookies = IDMLite.Core.Services.MediaUrl.SharesOrigin(url, finalUrl) ? _resolvedCookies ?? browserRequest?.Cookies : null,
            Referer = browserRequest?.Referer,
            UserAgent = browserRequest?.UserAgent,
            IsDirect = browserRequest?.Direct == true,
            ConnectionCount = connCount,
            DateAdded = DateTime.Now
        };

        IDMLite.Core.Services.AppLogger.Info("UI", $"User confirmed download | File='{fileName}' | Dir='{dir}' | Size={finalTaskSize} | Category={selectedCat} | Url='{IDMLite.Core.Services.AppLogger.SanitizeUrl(finalUrl)}'");
        return true;
    }

    private void BtnWinMinimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
}
