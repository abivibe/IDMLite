using System.Diagnostics;
using System.Text.RegularExpressions;
using IDMLite.Core.Services;

namespace IDMLite.Core;

public class YtDlpDownloader : IDisposable
{
    public string Url { get; }
    public string DestinationPath { get; }
    public string ActiveEngine { get; private set; } = "";
    public long SpeedLimitBytesPerSecond { get; set; }
    public int FragmentConcurrency { get; set; } = 8;
    public string? Cookies { get; set; }
    public string? Referer { get; set; }
    public string? UserAgent { get; set; }
    public DownloadStatus Status { get; private set; } = DownloadStatus.Queued;

    public long TotalBytes { get; private set; }
    public long DownloadedBytes { get; private set; }
    public double SpeedBytesPerSec { get; private set; }
    public TimeSpan? TimeRemaining { get; private set; }
    public double ProgressPercentage { get; private set; }

    public string? ComputedSha256 { get; private set; }
    public double VerificationProgress { get; private set; }

    public event EventHandler<DownloadProgressEventArgs>? ProgressChanged;
    public event EventHandler<DownloadStatus>? StatusChanged;
    public event EventHandler<string>? Completed;
    public event EventHandler<Exception>? Error;
    public event EventHandler<double>? VerificationProgressChanged;

    private Process? _process;
    private CancellationTokenSource? _cts;
    private readonly object _stateLock = new();

    public YtDlpDownloader(string url, string destinationPath)
    {
        Url = url;
        DestinationPath = destinationPath.EndsWith(".ts", StringComparison.OrdinalIgnoreCase)
            ? Path.ChangeExtension(destinationPath, ".mp4")
            : destinationPath;
    }

    private void SetStatus(DownloadStatus status)
    {
        lock (_stateLock)
        {
            Status = status;
        }
        StatusChanged?.Invoke(this, status);
    }

    public async Task StartAsync()
    {
        if (Status == DownloadStatus.Downloading) return;

        string? ytdlpPath = YtDlpHelper.FindYtDlpPath();
        if (string.IsNullOrEmpty(ytdlpPath))
        {
            throw new FileNotFoundException("yt-dlp.exe bulunamadı. YouTube ve sosyal medya videolarını en yüksek kalitede indirmek için yt-dlp gereklidir.");
        }

        string? ffmpegPath = YtDlpHelper.FindFfmpegPath();

        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

        try
        {
            SetStatus(DownloadStatus.Connecting);

            string? dir = Path.GetDirectoryName(DestinationPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            bool isYouTube = MediaUrl.HasHost(Url, "youtube.com", "youtu.be");
            bool isSocialNative = MediaUrl.IsSocialPage(Url);

            bool isAudioOnly = DestinationPath.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase) ||
                               DestinationPath.EndsWith(".m4a", StringComparison.OrdinalIgnoreCase) ||
                               DestinationPath.EndsWith(".mp3.IDMLDownload", StringComparison.OrdinalIgnoreCase) ||
                               DestinationPath.EndsWith(".m4a.IDMLDownload", StringComparison.OrdinalIgnoreCase);

            bool usesIdmlSuffix = DestinationPath.EndsWith(".IDMLDownload", StringComparison.OrdinalIgnoreCase);
            string targetMediaExt = isAudioOnly
                ? (DestinationPath.Contains(".m4a", StringComparison.OrdinalIgnoreCase) ? ".m4a" : ".mp3")
                : ".mp4";
            string ytDlpOutPath = usesIdmlSuffix
                ? DestinationPath + targetMediaExt
                : DestinationPath;

            if (string.IsNullOrEmpty(ffmpegPath))
                throw new InvalidOperationException(YtDlpFailure.Message("ffmpeg_missing"));

            bool downloaded = false;
            ActiveEngine = "yt-dlp";
            AppLogger.Info("VIDEO", $"YtDlpDownloader start | Url='{AppLogger.SanitizeUrl(Url)}' | Dest='{Path.GetFileName(DestinationPath)}' | AudioOnly={isAudioOnly}");

            async Task<(int ExitCode, string? LastError)> RunYtDlpOnceAsync(string? cookiesForRun, bool relaxedFallback = false)
            {
                if (relaxedFallback)
                {
                    try { if (File.Exists(ytDlpOutPath) && new FileInfo(ytDlpOutPath).Length == 0) File.Delete(ytDlpOutPath); } catch { }
                }

                var argsList = new List<string>
                {
                    "--newline",
                    "--no-colors",
                    "--no-playlist",
                    "--continue",
                    relaxedFallback ? "--force-overwrites" : "--no-overwrites",
                    "--retries", "8",
                    "--fragment-retries", "8",
                    "--retry-sleep", FormattableString.Invariant($"http:exp={1 + Random.Shared.NextDouble():0.00}:10"),
                    "--retry-sleep", "fragment:exp=1:10",
                    "--socket-timeout", "30",
                    "--buffer-size", "1024K"
                };
                if (SpeedLimitBytesPerSecond > 0)
                {
                    argsList.Add("--hls-prefer-native");
                    argsList.Add("--limit-rate");
                    argsList.Add(SpeedLimitBytesPerSecond.ToString(System.Globalization.CultureInfo.InvariantCulture));
                }
                argsList.Add("--concurrent-fragments");
                argsList.Add((SpeedLimitBytesPerSecond > 0 ? 1 : Math.Clamp(FragmentConcurrency, 1, 16)).ToString(System.Globalization.CultureInfo.InvariantCulture));

                if (isAudioOnly)
                {
                    string audioFmt = targetMediaExt.TrimStart('.');
                    argsList.Add("-f");
                    argsList.Add("bestaudio[ext=m4a]/bestaudio/best");
                    argsList.Add("-x");
                    argsList.Add("--audio-format");
                    argsList.Add(audioFmt);
                    argsList.Add("--audio-quality");
                    argsList.Add("0");
                }
                else if (relaxedFallback)
                {
                    // Universal resilient selector without forcing mp4 remux inside yt-dlp;
                    // UniversalVideoDownloader.EnsurePlayableMp4ContainerAsync will convert cleanly afterward.
                    argsList.Add("-f");
                    argsList.Add("bv*+ba/b");
                }
                else
                {
                    argsList.Add("-f");
                    argsList.Add(YtDlpInvocation.GetVideoSelector(Url));
                    argsList.Add("--merge-output-format");
                    argsList.Add("mp4");
                    argsList.Add("--remux-video");
                    argsList.Add("mp4");
                }

                if (!string.IsNullOrEmpty(ffmpegPath))
                {
                    string ffmpegArg = File.Exists(ffmpegPath) ? Path.GetDirectoryName(ffmpegPath)! : ffmpegPath;
                    argsList.Add("--ffmpeg-location");
                    argsList.Add(ffmpegArg);
                }

                // Never override extractor-specific User-Agent / Referer on native social platforms
                // (YouTube tv/visionos, TikTok JS challenge UA, Facebook externalhit UA).
                if (!isSocialNative)
                {
                    if (!string.IsNullOrWhiteSpace(Referer)) { argsList.Add("--referer"); argsList.Add(Referer); }
                    if (!string.IsNullOrWhiteSpace(UserAgent)) { argsList.Add("--user-agent"); argsList.Add(UserAgent); }
                }

                argsList.Add("-o");
                argsList.Add(ytDlpOutPath.Replace("%", "%%"));
                argsList.Add("--");
                argsList.Add(Url);

                var psi = new ProcessStartInfo
                {
                    FileName = ytdlpPath,
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    WindowStyle = ProcessWindowStyle.Hidden,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = System.Text.Encoding.UTF8,
                    StandardErrorEncoding = System.Text.Encoding.UTF8
                };

                using var invocation = new YtDlpInvocation(psi, Url, cookiesForRun);
                foreach (string arg in argsList) psi.ArgumentList.Add(arg);
                using var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
                _process = process;

                SetStatus(DownloadStatus.Downloading);
                string? runLastError = null;

                using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var idleLimit = TimeSpan.FromMinutes(5);
                idle.CancelAfter(idleLimit);
                process.OutputDataReceived += (s, e) =>
                {
                    if (!string.IsNullOrWhiteSpace(e.Data))
                    {
                        if (e.Data.Contains("ERROR:", StringComparison.OrdinalIgnoreCase))
                        {
                            runLastError = e.Data.Trim();
                        }
                        idle.CancelAfter(idleLimit);
                        ParseYtDlpOutput(e.Data);
                    }
                };

                process.ErrorDataReceived += (s, e) =>
                {
                    if (!string.IsNullOrWhiteSpace(e.Data))
                    {
                        if (e.Data.Contains("ERROR:", StringComparison.OrdinalIgnoreCase))
                        {
                            runLastError = e.Data.Trim();
                        }
                        idle.CancelAfter(idleLimit);
                        ParseYtDlpOutput(e.Data);
                    }
                };

                ct.ThrowIfCancellationRequested();
                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();

                try { await process.WaitForExitAsync(idle.Token).ConfigureAwait(false); }
                catch (OperationCanceledException)
                {
                    try { if (!process.HasExited) process.Kill(true); } catch { }
                    try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); } catch { }
                    ct.ThrowIfCancellationRequested();
                    throw new TimeoutException("yt-dlp beş dakika boyunca ilerleme bildirmedi.");
                }
                ct.ThrowIfCancellationRequested();
                return (process.ExitCode, runLastError);
            }

            // Route public MP4 transfers through the Rust worker. Authenticated
            // jobs retain the existing scoped cookie jar and extractor workflow.
            bool tryRust = isYouTube && !isAudioOnly && string.IsNullOrWhiteSpace(Cookies)
                && RustEngineHelper.IsAvailable && !File.Exists(ytDlpOutPath + ".part");
            if (tryRust)
            {
                ActiveEngine = "Rust";
                try { downloaded = await DownloadYouTubeWithRustAsync(ytDlpOutPath, ffmpegPath, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { throw; }
                catch (Exception error) { AppLogger.Warn("VIDEO", $"Rust transfer failed: {error.Message}"); }
            }
            int exitCode = 0;
            string? lastErrorDetails = null;
            if (!downloaded)
            {
                ActiveEngine = "yt-dlp";
                (exitCode, lastErrorDetails) = await RunYtDlpOnceAsync(Cookies).ConfigureAwait(false);
            }

            // If cookies caused auth/403/extractor failure (common on YouTube/TikTok with browser cookies),
            // retry cleanly once without browser cookies.
            if (exitCode != 0 && !string.IsNullOrWhiteSpace(Cookies))
            {
                AppLogger.Warn("VIDEO", $"yt-dlp failed with cookies (exit={exitCode}), retrying without cookies | Url='{AppLogger.SanitizeUrl(Url)}' | Err='{lastErrorDetails}'");
                Trace.TraceWarning("YTDLP_RETRY_WITHOUT_COOKIES url={0} exitCode={1}", Url, exitCode);
                (exitCode, lastErrorDetails) = await RunYtDlpOnceAsync(null).ConfigureAwait(false);
            }

            // If strict MP4 selector/remux failed (e.g. Opus-in-MP4 remux error or site-specific stream mismatch),
            // retry once with universal selector bv*+ba/b and let FFmpeg remux/transcode cleanly afterwards.
            if (exitCode != 0 && !isAudioOnly)
            {
                AppLogger.Warn("VIDEO", $"yt-dlp strict MP4 attempt failed (exit={exitCode}), retrying relaxed bv*+ba/b | Url='{AppLogger.SanitizeUrl(Url)}' | Err='{lastErrorDetails}'");
                (exitCode, lastErrorDetails) = await RunYtDlpOnceAsync(null, relaxedFallback: true).ConfigureAwait(false);
            }

            if (exitCode != 0)
            {
                var category = YtDlpFailure.Classify(lastErrorDetails);
                AppLogger.Warn("VIDEO", $"yt-dlp process failed | Category={category} | Exit={exitCode} | Url='{AppLogger.SanitizeUrl(Url)}' | Err='{lastErrorDetails}'");
                Trace.TraceWarning("YTDLP_PROCESS_FAILED category={0} exitCode={1}", category, exitCode);
                if (isYouTube && !isAudioOnly && !tryRust && RustEngineHelper.IsAvailable)
                {
                    ActiveEngine = "Rust";
                    AppLogger.Info("VIDEO", $"Trying Tydle Rust fallback | Url='{AppLogger.SanitizeUrl(Url)}'");
                    try { downloaded = await DownloadYouTubeWithRustAsync(ytDlpOutPath, ffmpegPath, ct).ConfigureAwait(false); }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception rustEx)
                    {
                        AppLogger.Warn("VIDEO", $"Tydle Rust fallback failed: {rustEx.Message}");
                        Trace.TraceWarning("YOUTUBE_FALLBACK_FAILED");
                    }
                }
                if (!downloaded)
                {
                    throw new InvalidOperationException($"{YtDlpFailure.Message(category)} (yt-dlp: {exitCode})");
                }
            }

            ct.ThrowIfCancellationRequested();

            // Locate the produced file (handles yt-dlp extension adjustments, .mkv/.webm fallback outputs, and .IDMLDownload staging)
            string finalPath = ytDlpOutPath;
            if (!File.Exists(finalPath) || new FileInfo(finalPath).Length == 0)
            {
                foreach (string candidate in new[]
                {
                    DestinationPath,
                    Path.ChangeExtension(ytDlpOutPath, ".mp4"),
                    ytDlpOutPath + ".mp4",
                    Path.ChangeExtension(DestinationPath, ".mp4"),
                    DestinationPath + ".mp4",
                    Path.ChangeExtension(ytDlpOutPath, ".mkv"),
                    ytDlpOutPath + ".mkv",
                    Path.ChangeExtension(ytDlpOutPath, ".webm"),
                    ytDlpOutPath + ".webm",
                    Path.ChangeExtension(ytDlpOutPath, ".mov"),
                    Path.ChangeExtension(ytDlpOutPath, ".flv"),
                    Path.ChangeExtension(ytDlpOutPath, ".mp3"),
                    Path.ChangeExtension(ytDlpOutPath, ".m4a")
                })
                {
                    if (File.Exists(candidate) && new FileInfo(candidate).Length > 0)
                    {
                        finalPath = candidate;
                        break;
                    }
                }
            }

            if (File.Exists(finalPath) && !isAudioOnly)
            {
                if (!UniversalVideoDownloader.IsValidMp4Container(finalPath))
                {
                    try
                    {
                        AppLogger.Info("VIDEO", $"Remuxing non-MP4 container '{Path.GetFileName(finalPath)}' into playable MP4...");
                        string mp4Target = finalPath.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)
                            ? finalPath
                            : Path.ChangeExtension(ytDlpOutPath, ".mp4");
                        await UniversalVideoDownloader.EnsurePlayableMp4ContainerAsync(finalPath, mp4Target, ct).ConfigureAwait(false);
                        if (!string.Equals(finalPath, mp4Target, StringComparison.OrdinalIgnoreCase) && File.Exists(mp4Target))
                        {
                            try { File.Delete(finalPath); } catch { }
                            finalPath = mp4Target;
                        }
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception remuxEx)
                    {
                        AppLogger.Warn("VIDEO", $"Container remux warning: {remuxEx.Message}");
                    }
                }

                try
                {
                    await EnsureWindowsPlayableVideoCodecAsync(finalPath, ffmpegPath, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { throw; }
                catch { }

                try
                {
                    await Mp4Fixer.FixDurationIfNeededAsync(finalPath, cancellationToken: ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { throw; }
                catch { }
            }

            if (usesIdmlSuffix && File.Exists(finalPath) &&
                !string.Equals(finalPath, DestinationPath, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    if (File.Exists(DestinationPath)) File.Delete(DestinationPath);
                    File.Move(finalPath, DestinationPath);
                    finalPath = DestinationPath;
                }
                catch (Exception moveEx)
                {
                    AppLogger.Warn("VIDEO", $"Staging move retry note: {moveEx.Message}");
                }
            }

            if (File.Exists(finalPath))
            {
                var fi = new FileInfo(finalPath);
                TotalBytes = fi.Length;
                DownloadedBytes = fi.Length;
            }

            if (!File.Exists(finalPath) || new FileInfo(finalPath).Length == 0)
                throw new IOException("İndirme motoru geçerli bir çıktı dosyası üretmedi.");

            // Verification phase
            SetStatus(DownloadStatus.Verifying);
            try
            {
                var verifyProg = new Progress<double>(p =>
                {
                    VerificationProgress = p;
                    VerificationProgressChanged?.Invoke(this, p);
                });
                ComputedSha256 = await ChecksumHelper.ComputeHashAsync(finalPath, "SHA256", verifyProg, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { throw; }

            ct.ThrowIfCancellationRequested();
            SetStatus(DownloadStatus.Completed);
            AppLogger.Info("VIDEO", $"YtDlpDownloader completed | Engine={ActiveEngine} | File='{Path.GetFileName(finalPath)}' | Bytes={TotalBytes}");
            Completed?.Invoke(this, finalPath);
        }
        catch (OperationCanceledException)
        {
            try { if (_process is { HasExited: false }) _process.Kill(true); } catch { }
            SetStatus(DownloadStatus.Paused);
            throw;
        }
        catch (Exception ex)
        {
            AppLogger.Error("VIDEO", $"YtDlpDownloader error | Engine={ActiveEngine} | Url='{AppLogger.SanitizeUrl(Url)}'", ex);
            SetStatus(DownloadStatus.Error);
            Error?.Invoke(this, ex);
            throw;
        }
    }

    private static async Task EnsureWindowsPlayableVideoCodecAsync(string mp4Path, string? ffmpegPath, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(ffmpegPath) || !File.Exists(mp4Path)) return;
        string? ffprobePath = YtDlpHelper.FindFfprobePath();
        if (string.IsNullOrEmpty(ffprobePath)) return;

        string videoCodec = "";
        try
        {
            var probePsi = new ProcessStartInfo
            {
                FileName = ffprobePath,
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            probePsi.ArgumentList.Add("-v");
            probePsi.ArgumentList.Add("error");
            probePsi.ArgumentList.Add("-select_streams");
            probePsi.ArgumentList.Add("v:0");
            probePsi.ArgumentList.Add("-show_entries");
            probePsi.ArgumentList.Add("stream=codec_name");
            probePsi.ArgumentList.Add("-of");
            probePsi.ArgumentList.Add("default=noprint_wrappers=1:nokey=1");
            probePsi.ArgumentList.Add(mp4Path);

            using var probe = Process.Start(probePsi);
            if (probe != null)
            {
                videoCodec = (await probe.StandardOutput.ReadToEndAsync(ct).ConfigureAwait(false)).Trim().ToLowerInvariant();
                await probe.WaitForExitAsync(ct).ConfigureAwait(false);
            }
        }
        catch { return; }

        // Windows standard players play AV1/VP9 MP4 as audio-only without paid codec packs.
        if (videoCodec is not ("av1" or "vp9" or "vp8")) return;

        string tempOut = Path.Combine(
            Path.GetDirectoryName(mp4Path) ?? Path.GetTempPath(),
            $".idmlite_h264_{Guid.NewGuid():N}.mp4");
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = ffmpegPath,
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardError = true,
                RedirectStandardOutput = true
            };
            foreach (string arg in new[] { "-y", "-i", mp4Path, "-c:v", "libx264", "-preset", "veryfast", "-crf", "21", "-pix_fmt", "yuv420p", "-c:a", "aac", "-b:a", "192k", "-movflags", "+faststart", tempOut })
                psi.ArgumentList.Add(arg);

            using var proc = Process.Start(psi);
            if (proc != null)
            {
                _ = proc.StandardError.ReadToEndAsync(ct);
                _ = proc.StandardOutput.ReadToEndAsync(ct);
                await proc.WaitForExitAsync(ct).ConfigureAwait(false);
                if (proc.ExitCode == 0 && File.Exists(tempOut) && new FileInfo(tempOut).Length > 1024)
                {
                    File.Move(tempOut, mp4Path, overwrite: true);
                }
            }
        }
        finally
        {
            try { if (File.Exists(tempOut)) File.Delete(tempOut); } catch { }
        }
    }

    private Task<bool> DownloadYouTubeWithRustAsync(string targetPath, string? ffmpeg, CancellationToken ct)
    {
        SetStatus(DownloadStatus.Downloading);
        var progress = new Progress<RustProgressDto>(p => {
            DownloadedBytes = p.DownloadedBytes; TotalBytes = p.TotalBytes;
            SpeedBytesPerSec = p.Speed; ProgressPercentage = Math.Clamp(p.Percentage, 0, 100);
            TimeRemaining = p.Speed > 0 && p.TotalBytes > p.DownloadedBytes
                ? TimeSpan.FromSeconds((p.TotalBytes - p.DownloadedBytes) / p.Speed) : null;
            ProgressChanged?.Invoke(this, new DownloadProgressEventArgs {
                DownloadedBytes = DownloadedBytes, TotalBytes = TotalBytes,
                SpeedBytesPerSec = SpeedBytesPerSec, ProgressPercentage = ProgressPercentage,
                TimeRemaining = TimeRemaining
            });
        });
        return RustEngineHelper.DownloadYouTubeAsync(Url, targetPath, ffmpeg, progress, ct, SpeedLimitBytesPerSecond);
    }

    private void ParseYtDlpOutput(string line)
    {
        var update = RustEngine.yt_progress(line);
        if (update.Kind == 2) { SetStatus(DownloadStatus.Assembling); return; }
        if (update.Kind != 1) return;
        ProgressPercentage = update.Percent;
        TotalBytes = update.Total;
        DownloadedBytes = (long)(TotalBytes * (ProgressPercentage / 100.0));
        if (update.Speed >= 0) SpeedBytesPerSec = update.Speed;
        if (update.Eta >= 0) TimeRemaining = TimeSpan.FromSeconds(update.Eta);
        ProgressChanged?.Invoke(this, new DownloadProgressEventArgs
        {
            DownloadedBytes = DownloadedBytes, TotalBytes = TotalBytes,
            ProgressPercentage = ProgressPercentage, SpeedBytesPerSec = SpeedBytesPerSec,
            TimeRemaining = TimeRemaining, Segments = new List<DownloadSegment>()
        });
    }

    public void Pause()
    {
        try
        {
            _cts?.Cancel();
            if (_process != null && !_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
            }
            SetStatus(DownloadStatus.Paused);
        }
        catch { }
    }

    public void Dispose()
    {
        try
        {
            _cts?.Cancel();
            _cts?.Dispose();
            if (_process != null && !_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
            }
            _process?.Dispose();
        }
        catch { }
    }
}
