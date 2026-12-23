using System.Collections.ObjectModel;
using System.Text.Json;
using IDMLite.Core.Services;

namespace IDMLite.Core;

public class DownloadQueueManager : IDisposable
{
    private string AppDataFolder => _settingsManager.StorageDirectory;
    private string QueueFile => Path.Combine(AppDataFolder, "downloads.json");

    private readonly SettingsManager _settingsManager;
    public SettingsManager Settings => _settingsManager;
    private readonly SpeedLimiter _sharedSpeedLimiter;
    private readonly SpeedLimiter _automaticBudget = new();
    private readonly BandwidthBudget _bandwidth = new();
    private readonly object _lock = new();
    private readonly HashSet<Guid> _running = new();
    private readonly HashSet<Guid> _pauseRequested = new();
    private readonly HashSet<Guid> _restartRequested = new();
    private readonly CancellationTokenSource _lifetime = new();

    public ObservableCollection<DownloadTask> Tasks { get; } = new();

    public List<DownloadTask> GetTasksSnapshot()
    {
        lock (_lock)
        {
            return Tasks.ToList();
        }
    }

    public event EventHandler<DownloadTask>? TaskAdded;
    public event EventHandler<DownloadTask>? TaskUpdated;
    public event EventHandler<DownloadTask>? TaskCompleted;
    public event EventHandler<DownloadTask>? TaskRemoved;
    public event EventHandler<double>? TotalSpeedChanged;

    public DownloadQueueManager(SettingsManager settingsManager)
    {
        _settingsManager = settingsManager;
        long limit = _settingsManager.Current.SpeedLimitEnabled ? _settingsManager.Current.SpeedLimitBytesPerSec : 0;
        _sharedSpeedLimiter = new SpeedLimiter(limit) { Parent = _automaticBudget };

        LoadQueue();
        SaveQueue();
        _ = RunQueueSchedulerAsync();
        _ = CheckpointLoopAsync();
    }

    public void UpdateSpeedLimit(long maxBytesPerSec, bool enabled)
    {
        _sharedSpeedLimiter.MaxBytesPerSecond = enabled ? maxBytesPerSec : 0;
    }

    public void SetTaskSpeedLimit(DownloadTask task, long bytesPerSecond)
    {
        task.SpeedLimitBytesPerSecond = Math.Max(0, bytesPerSecond);
        if (task.TransferLimiter != null) task.TransferLimiter.MaxBytesPerSecond = task.SpeedLimitBytesPerSecond;
        if ((task.YtDlpEngine != null || task.HlsEngine != null || task.UniversalVideoEngine?.UsesExternalDownloader == true) &&
            task.Status is DownloadStatus.Downloading or DownloadStatus.Connecting)
        {
            Pause(task);
            Start(task);
        }
        SaveQueue();
    }

    public void Add(DownloadTask task, bool autoStart = false)
    {
        lock (_lock)
        {
            if (string.IsNullOrWhiteSpace(task.SaveDirectory))
            {
                task.SaveDirectory = _settingsManager.GetDirectoryForCategory(task.Category);
            }

            if (task.ConnectionCount <= 0)
            {
                task.ConnectionCount = _settingsManager.Current.MaxConnectionsPerDownload;
            }

            task.UseStaging = true;
            task.Status = autoStart ? DownloadStatus.Queued : DownloadStatus.Paused;
            task.ResumeOnRestart = autoStart;
            task.RecoveryFilePath = RecoveryStore.PathFor(_settingsManager.Current.MetadataDirectory, task.Id);
            RecoveryStore.SaveTask(task);
            Tasks.Insert(0, task);
        }

        SaveQueue();
        AppLogger.Info("QUEUE", $"Task added | Id={task.Id} | File='{task.FileName}' | Dir='{task.SaveDirectory}' | Size={task.TotalSize} | AutoStart={autoStart} | Url='{AppLogger.SanitizeUrl(task.Url)}'");
        TaskAdded?.Invoke(this, task);

        if (autoStart)
        {
            TriggerScheduler();
        }
    }

    public void Start(DownloadTask task)
    {
        lock (_lock)
        {
            if (_running.Contains(task.Id))
            {
                if (_pauseRequested.Contains(task.Id)) _restartRequested.Add(task.Id);
                return;
            }
            if (task.Status is DownloadStatus.Downloading or DownloadStatus.Connecting) return;
            task.Status = DownloadStatus.Queued;
            task.ResumeOnRestart = true;
            task.RetryAfterUtc = null;
        }
        SaveQueue();
        AppLogger.Info("QUEUE", $"Task started/resumed | Id={task.Id} | File='{task.FileName}'");
        TaskUpdated?.Invoke(this, task);
        TriggerScheduler();
    }

    public void Pause(DownloadTask task)
    {
        lock (_lock)
        {
            if (_running.Contains(task.Id)) _pauseRequested.Add(task.Id);
            _restartRequested.Remove(task.Id);
            task.ResumeOnRestart = false;
            task.HlsEngine?.Pause();
            task.YtDlpEngine?.Pause();
            task.UniversalVideoEngine?.Pause();
            task.Downloader?.Pause();
            task.Status = DownloadStatus.Paused;
            task.SpeedBytesPerSec = 0;
            task.TimeRemaining = null;
        }
        SaveQueue();
        AppLogger.Info("QUEUE", $"Task paused | Id={task.Id} | File='{task.FileName}'");
        TaskUpdated?.Invoke(this, task);
        TriggerScheduler();
    }

    public void PauseAll()
    {
        lock (_lock)
        {
            foreach (var task in Tasks.Where(t => t.Status is DownloadStatus.Downloading or DownloadStatus.Queued or DownloadStatus.Connecting or DownloadStatus.Assembling or DownloadStatus.Verifying))
            {
                Pause(task);
            }
        }
    }

    public void ResumeAll()
    {
        foreach (var task in GetTasksSnapshot().Where(t => t.Status == DownloadStatus.Paused)) Start(task);
    }

    public void Remove(DownloadTask task, bool deleteFiles = false)
    {
        bool completed = task.Status == DownloadStatus.Completed;
        Pause(task);

        lock (_lock)
        {
            Tasks.Remove(task);
            if (task.RecoveryFilePath != null) RecoveryStore.Delete(task.RecoveryFilePath);
            if (!_running.Contains(task.Id))
            {
            task.Downloader?.Dispose();
            task.Downloader = null;
            task.HlsEngine?.Dispose();
            task.HlsEngine = null;
            task.YtDlpEngine?.Dispose();
            task.YtDlpEngine = null;
            task.UniversalVideoEngine?.Dispose();
            task.UniversalVideoEngine = null;
            }
        }

        if (deleteFiles)
        {
            try
            {
                if ((!task.UseStaging || completed) && File.Exists(task.FullPath))
                {
                    File.Delete(task.FullPath);
                }
                if (task.UseStaging)
                {
                    if (File.Exists(task.WorkingPath)) File.Delete(task.WorkingPath);
                    if (File.Exists(task.MediaWorkingPath)) File.Delete(task.MediaWorkingPath);
                    if (File.Exists(task.MediaWorkingPath + ".mp4")) File.Delete(task.MediaWorkingPath + ".mp4");
                    if (File.Exists(task.MediaWorkingPath + ".idmlite.part")) File.Delete(task.MediaWorkingPath + ".idmlite.part");
                }
                string meta = task.FullPath + ".idmlite.meta";
                if (File.Exists(meta))
                {
                    File.Delete(meta);
                }
            }
            catch { }
        }

        SaveQueue();
        AppLogger.Info("QUEUE", $"Task removed | Id={task.Id} | File='{task.FileName}' | DeleteFiles={deleteFiles}");
        TaskRemoved?.Invoke(this, task);
    }

    private readonly SemaphoreSlim _schedulerTrigger = new(0, 100);

    private void TriggerScheduler()
    {
        try
        {
            if (_schedulerTrigger.CurrentCount == 0)
                _schedulerTrigger.Release();
        }
        catch { }
    }

    private async Task RunQueueSchedulerAsync()
    {
        while (!_lifetime.IsCancellationRequested)
        {
            try
            {
                int maxConcurrent = _settingsManager.Current.MaxConcurrentDownloads;
                List<DownloadTask> queuedToStart = new();

                int activeCount;
                lock (_lock)
                {
                    foreach (var retry in Tasks.Where(t => t.Status == DownloadStatus.Error && t.ResumeOnRestart &&
                        _settingsManager.Current.ResumeInterruptedDownloads && t.RetryAfterUtc <= DateTime.UtcNow))
                        retry.Status = DownloadStatus.Queued;
                    activeCount = _running.Count;
                    int slotsAvailable = Math.Max(0, maxConcurrent - activeCount);

                    if (slotsAvailable > 0)
                    {
                        queuedToStart = Tasks
                            .Where(t => t.Status == DownloadStatus.Queued && !_running.Contains(t.Id))
                            .Take(slotsAvailable)
                            .ToList();
                        foreach (var next in queuedToStart)
                        {
                            _running.Add(next.Id);
                            _pauseRequested.Remove(next.Id);
                            next.Status = DownloadStatus.Connecting;
                        }
                    }
                }

                foreach (var task in queuedToStart)
                {
                    _ = ExecuteDownloadTaskAsync(task);
                }

                // Calculate total speed
                double totalSpeed = 0;
                lock (_lock)
                {
                    totalSpeed = Tasks.Where(t => t.Status == DownloadStatus.Downloading).Sum(t => t.SpeedBytesPerSec);
                }
                // Sample the aggregate after throttling, never each connection separately.
                _automaticBudget.MaxBytesPerSecond = _bandwidth.Sample(
                    _sharedSpeedLimiter.Transferred, Environment.TickCount64 / 1000d, activeCount > 0 && _sharedSpeedLimiter.MaxBytesPerSecond == 0);
                TotalSpeedChanged?.Invoke(this, totalSpeed);

                await _schedulerTrigger.WaitAsync(1000, _lifetime.Token).ConfigureAwait(false);
            }
            catch { }
        }
    }

    private async Task ExecuteDownloadTaskAsync(DownloadTask task)
    {
        try
        {
            lock (_lock)
            {
                if (_pauseRequested.Contains(task.Id) || !Tasks.Contains(task)) return;
            }
            task.ErrorMessage = null;
            var limiter = new SpeedLimiter(task.SpeedLimitBytesPerSecond) { Parent = _sharedSpeedLimiter };
            task.TransferLimiter = limiter;
            string? actualOutput = null;
            SaveQueue();
            if (task.ReadyOutput != null)
            {
                await RecoverPublicationAsync(task).ConfigureAwait(false);
                return;
            }
            // Enforce .mp4 for any video or HLS task that might have had .ts
            if (task.FileName.EndsWith(".ts", StringComparison.OrdinalIgnoreCase))
            {
                task.FileName = Path.ChangeExtension(task.FileName, ".mp4");
            }

            // Normalize GitHub /blob/ and /raw/ links
            task.Url = SegmentedDownloader.NormalizeGitHubRawUrl(task.Url);

            // Recover the original social platform URL when a raw CDN fragment (googlevideo, fbcdn, tiktokcdn) was handed off with a social Referer
            task.Url = MediaUrl.RecoverSocialPageUrl(task.Url, task.Referer);

            task.Status = DownloadStatus.Connecting;
            AppLogger.Info("QUEUE", $"Executing task | Id={task.Id} | File='{task.FileName}' | Social={task.IsSocialVideo} | HLS={task.IsHls} | Direct={task.IsDirect} | Url='{AppLogger.SanitizeUrl(task.Url)}'");
            TaskUpdated?.Invoke(this, task);

            if ((task.IsSocialVideo || task.IsHls) && YtDlpHelper.IsAvailable)
            {
                if (task.Url.Contains("instagram.com", StringComparison.OrdinalIgnoreCase))
                {
                    task.Url = Resolvers.InstagramResolver.NormalizeInstagramPostUrl(task.Url);
                    var cachedIg = Resolvers.InstagramResolver.TryGetCachedResult(task.Url);
                    if (cachedIg != null && !string.IsNullOrWhiteSpace(cachedIg.DirectUrl) &&
                        !cachedIg.DirectUrl.Contains("instagram.com/p/", StringComparison.OrdinalIgnoreCase) &&
                        !cachedIg.DirectUrl.Contains("instagram.com/reel/", StringComparison.OrdinalIgnoreCase))
                    {
                        if (string.IsNullOrWhiteSpace(task.FallbackStreamUrl))
                        {
                            task.FallbackStreamUrl = cachedIg.DirectUrl;
                        }
                        if (task.TotalSize <= 0 && cachedIg.FileSize.HasValue && cachedIg.FileSize.Value > 0)
                        {
                            task.TotalSize = cachedIg.FileSize.Value;
                        }
                    }
                }

                var ytDlp = new YtDlpDownloader(task.Url, task.MediaWorkingPath)
                {
                    SpeedLimitBytesPerSecond = limiter.EffectiveLimit,
                    FragmentConcurrency = _settingsManager.Current.MaxConnectionsPerDownload,
                    Cookies = task.Cookies,
                    Referer = task.Referer,
                    UserAgent = task.UserAgent
                };
                task.YtDlpEngine = ytDlp;

                ytDlp.ProgressChanged += (s, e) =>
                {
                    task.DownloadedSize = e.DownloadedBytes;
                    task.TotalSize = e.TotalBytes;
                    task.SpeedBytesPerSec = e.SpeedBytesPerSec;
                    task.TimeRemaining = e.TimeRemaining;
                    TaskUpdated?.Invoke(this, task);
                };

                ytDlp.StatusChanged += (s, status) =>
                {
                    task.Status = status == DownloadStatus.Completed ? DownloadStatus.Verifying : status;
                    TaskUpdated?.Invoke(this, task);
                };

                ytDlp.VerificationProgressChanged += (s, p) =>
                {
                    task.VerificationProgress = p;
                    TaskUpdated?.Invoke(this, task);
                };

                ytDlp.Completed += (s, finalFile) =>
                {
                    actualOutput = finalFile;
                    task.ActualChecksum = ytDlp.ComputedSha256;
                    task.IsVerified = !string.IsNullOrEmpty(task.ActualChecksum);
                };

                try
                {
                    await ytDlp.StartAsync().ConfigureAwait(false);
                    task.DownloadedSize = ytDlp.DownloadedBytes;
                    task.TotalSize = ytDlp.TotalBytes;
                }
                catch (Exception ex) when (ex is not OperationCanceledException &&
                                           !string.IsNullOrWhiteSpace(task.FallbackStreamUrl) &&
                                           task.FallbackStreamUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                {
                    AppLogger.Warn("QUEUE", $"YtDlpEngine failed for '{task.FileName}', switching to FallbackStreamUrl | {ex.Message}");
                    ytDlp.Dispose();
                    task.YtDlpEngine = null;
                    task.FileName = UniversalVideoDownloader.EnsureMp4Extension(task.FileName);
                    task.ConnectionCount = _settingsManager.Current.MaxConnectionsPerDownload;

                    var univFallback = new UniversalVideoDownloader(task.FallbackStreamUrl, task.MediaWorkingPath, limiter)
                    {
                        UseStaging = task.UseStaging,
                        DestinationNameHint = task.FileName,
                        CookieSourceUrl = task.Url,
                        RecoveryFilePath = task.RecoveryFilePath,
                        ConnectionCount = task.ConnectionCount,
                        Referer = task.Referer,
                        UserAgent = task.UserAgent,
                        Cookies = task.Cookies,
                        CustomHeaders = task.CustomHeaders,
                        TotalBytes = task.TotalSize
                    };
                    task.UniversalVideoEngine = univFallback;

                    univFallback.ProgressChanged += (s, e) =>
                    {
                        task.DownloadedSize = e.DownloadedBytes;
                        if (e.TotalBytes > 0) task.TotalSize = e.TotalBytes;
                        task.SpeedBytesPerSec = e.SpeedBytesPerSec;
                        task.TimeRemaining = e.TimeRemaining;
                        TaskUpdated?.Invoke(this, task);
                    };

                    univFallback.StatusChanged += (s, status) =>
                    {
                        task.Status = status == DownloadStatus.Completed ? DownloadStatus.Verifying : status;
                        TaskUpdated?.Invoke(this, task);
                    };

                    univFallback.VerificationProgressChanged += (s, p) =>
                    {
                        task.VerificationProgress = p;
                        TaskUpdated?.Invoke(this, task);
                    };

                    univFallback.Completed += (s, finalFile) =>
                    {
                        actualOutput = finalFile;
                        task.ActualChecksum = univFallback.ComputedSha256;
                        task.IsVerified = !string.IsNullOrEmpty(task.ActualChecksum);
                    };

                    await univFallback.StartAsync().ConfigureAwait(false);
                    task.DownloadedSize = univFallback.DownloadedBytes;
                    if (task.TotalSize <= 0) task.TotalSize = univFallback.DownloadedBytes;
                }
            }
            else if (task.IsHls)
            {
                var hls = new HlsDownloader(task.Url, task.MediaWorkingPath, _settingsManager.Current.MaxConnectionsPerDownload, limiter)
                {
                    Referer = task.Referer,
                    UserAgent = task.UserAgent,
                    Cookies = task.Cookies
                };
                task.HlsEngine = hls;

                hls.ProgressChanged += (s, e) =>
                {
                    task.DownloadedSize = e.DownloadedBytes;
                    task.TotalSize = e.TotalBytes;
                    task.SpeedBytesPerSec = e.SpeedBytesPerSec;
                    task.TimeRemaining = e.TimeRemaining;
                    TaskUpdated?.Invoke(this, task);
                };

                hls.StatusChanged += (s, status) =>
                {
                    task.Status = status == DownloadStatus.Completed ? DownloadStatus.Verifying : status;
                    TaskUpdated?.Invoke(this, task);
                };

                hls.VerificationProgressChanged += (s, p) =>
                {
                    task.VerificationProgress = p;
                    TaskUpdated?.Invoke(this, task);
                };

                hls.Completed += (s, finalFile) =>
                {
                    actualOutput = finalFile;
                    task.ActualChecksum = hls.ComputedSha256;
                    task.IsVerified = !string.IsNullOrEmpty(task.ActualChecksum);
                };

                await hls.StartAsync().ConfigureAwait(false);
                task.DownloadedSize = hls.TotalBytesDownloaded;
                if (task.TotalSize <= 0) task.TotalSize = hls.TotalBytesDownloaded;
            }
            else if (UniversalVideoDownloader.ShouldHandleTask(task))
            {
                task.FileName = UniversalVideoDownloader.EnsureMp4Extension(task.FileName);
                task.ConnectionCount = _settingsManager.Current.MaxConnectionsPerDownload;

                var univ = new UniversalVideoDownloader(task.Url, task.MediaWorkingPath, limiter)
                {
                    UseStaging = task.UseStaging,
                    DestinationNameHint = task.FileName,
                    RecoveryFilePath = task.RecoveryFilePath,
                    ConnectionCount = task.ConnectionCount,
                    Referer = task.Referer,
                    UserAgent = task.UserAgent,
                    Cookies = task.Cookies,
                    CustomHeaders = task.CustomHeaders,
                    TotalBytes = task.TotalSize
                };
                task.UniversalVideoEngine = univ;

                univ.ProgressChanged += (s, e) =>
                {
                    task.DownloadedSize = e.DownloadedBytes;
                    if (e.TotalBytes > 0) task.TotalSize = e.TotalBytes;
                    task.SpeedBytesPerSec = e.SpeedBytesPerSec;
                    task.TimeRemaining = e.TimeRemaining;
                    TaskUpdated?.Invoke(this, task);
                };

                univ.StatusChanged += (s, status) =>
                {
                    task.Status = status == DownloadStatus.Completed ? DownloadStatus.Verifying : status;
                    TaskUpdated?.Invoke(this, task);
                };

                univ.VerificationProgressChanged += (s, p) =>
                {
                    task.VerificationProgress = p;
                    TaskUpdated?.Invoke(this, task);
                };

                univ.Completed += (s, finalFile) =>
                {
                    actualOutput = finalFile;
                    task.ActualChecksum = univ.ComputedSha256;
                    task.IsVerified = !string.IsNullOrEmpty(task.ActualChecksum);
                };

                await univ.StartAsync().ConfigureAwait(false);
                task.DownloadedSize = univ.DownloadedBytes;
                if (univ.TotalBytes > 0) task.TotalSize = univ.TotalBytes;
            }
            else
            {
                // Reset stale single-connection values saved by older video downloads.
                int available = Math.Clamp(_settingsManager.Current.MaxConnectionsPerDownload, 1, 32);
                task.ConnectionCount = task.ConnectionCount <= 1 ? available : Math.Min(task.ConnectionCount, available);
                var downloader = new SegmentedDownloader(
                    task.Url,
                    task.WorkingPath,
                    task.ConnectionCount,
                    limiter)
                {
                    Referer = task.Referer,
                    UserAgent = task.UserAgent,
                    Cookies = task.Cookies,
                    CustomHeaders = task.CustomHeaders,
                    SkipResolver = task.IsDirect,
                    DestinationNameHint = task.FileName,
                    RecoveryFilePath = task.RecoveryFilePath,
                    TotalBytes = task.TotalSize
                };
                if (task.ResolveArchiveDestination)
                    downloader.ResolveDestinationAfterProbe = name => ResolveArchiveDestination(task, name);

                task.Downloader = downloader;

                downloader.ProgressChanged += (s, e) =>
                {
                    task.DownloadedSize = e.DownloadedBytes;
                    task.TotalSize = e.TotalBytes;
                    task.SpeedBytesPerSec = e.SpeedBytesPerSec;
                    task.TimeRemaining = e.TimeRemaining;
                    task.Segments = e.Segments;
                    TaskUpdated?.Invoke(this, task);
                };

                downloader.StatusChanged += (s, status) =>
                {
                    task.Status = status == DownloadStatus.Completed ? DownloadStatus.Verifying : status;
                    TaskUpdated?.Invoke(this, task);
                };

                downloader.VerificationProgressChanged += (s, p) =>
                {
                    task.VerificationProgress = p;
                    TaskUpdated?.Invoke(this, task);
                };

                await downloader.StartAsync().ConfigureAwait(false);
                task.DownloadedSize = downloader.DownloadedBytes;
                task.TotalSize = downloader.TotalBytes;
            }

            lock (_lock)
            {
                if (_pauseRequested.Contains(task.Id) || !Tasks.Contains(task) || task.Status == DownloadStatus.Paused) return;
            }
            string output = actualOutput ?? task.WorkingPath;
            if (!File.Exists(output)) throw new IOException("İndirme motoru çıktı dosyası üretmedi.");

            string? computedHash = task.Downloader?.ComputedSha256
                                   ?? task.HlsEngine?.ComputedSha256
                                   ?? task.YtDlpEngine?.ComputedSha256
                                   ?? task.UniversalVideoEngine?.ComputedSha256;
            if (string.IsNullOrEmpty(computedHash) && File.Exists(output))
            {
                try
                {
                    computedHash = await ChecksumHelper.ComputeHashAsync(output, task.ChecksumType ?? "SHA256").ConfigureAwait(false);
                }
                catch { }
            }

            task.ActualChecksum = computedHash;
            task.VerificationProgress = 100.0;
            task.ErrorMessage = null;
            task.SpeedBytesPerSec = 0;
            task.TimeRemaining = null;
            task.ResumeOnRestart = false;
            task.RetryCount = 0;

            bool checksumMatches = string.IsNullOrWhiteSpace(task.ExpectedChecksum) ||
                string.Equals(task.ActualChecksum?.Trim(), task.ExpectedChecksum.Trim(), StringComparison.OrdinalIgnoreCase);
            if (!checksumMatches)
            {
                task.Status = DownloadStatus.Error;
                task.ErrorMessage = "Doğrulama Başarısız (Özet uyuşmazlığı)";
                task.IsVerified = false;
                AppLogger.Error("QUEUE", $"Checksum mismatch | Id={task.Id} | File='{task.FileName}' | Expected={task.ExpectedChecksum} | Actual={task.ActualChecksum}");
            }
            else
            {
                lock (_lock)
                {
                    if (_pauseRequested.Contains(task.Id) || !Tasks.Contains(task)) return;
                    task.IsVerified = !string.IsNullOrWhiteSpace(computedHash);
                    if (task.UseStaging)
                    {
                        if (actualOutput != null)
                        {
                            string name = task.UniversalVideoEngine?.SuggestedTitle ?? task.FileName;
                            string outExt = Path.GetExtension(output);
                            if (!string.IsNullOrEmpty(outExt) && !outExt.Equals(".IDMLDownload", StringComparison.OrdinalIgnoreCase))
                                task.FileName = Path.ChangeExtension(name, outExt);
                            else if (task.UniversalVideoEngine?.SuggestedTitle != null)
                                task.FileName = Path.ChangeExtension(name, Path.GetExtension(task.FileName));
                        }
                        ReserveFinalName(task);
                        task.ReadyOutput = output;
                        RecoveryStore.SaveTask(task);
                        MoveFileWithRetry(output, task.FullPath);
                        task.ReadyOutput = null;
                    }
                    else if (actualOutput != null)
                    {
                        task.FileName = Path.GetFileName(output);
                        task.SaveDirectory = Path.GetDirectoryName(output)!;
                    }
                    task.Status = DownloadStatus.Completed;
                }
                AppLogger.Info("QUEUE", $"Task completed | Id={task.Id} | Path='{task.FullPath}' | Bytes={task.DownloadedSize} | Verified={task.IsVerified}");
            }

            SaveQueue();
            if (task.Status == DownloadStatus.Completed) TaskCompleted?.Invoke(this, task);
            TaskUpdated?.Invoke(this, task);
        }
        catch (OperationCanceledException) when (PauseWasRequested(task))
        {
            task.Status = DownloadStatus.Paused;
            task.SpeedBytesPerSec = 0;
            task.TimeRemaining = null;
            AppLogger.Info("QUEUE", $"Task paused by user | Id={task.Id} | File='{task.FileName}'");
            TaskUpdated?.Invoke(this, task);
        }
        catch (Exception ex)
        {
            task.Status = DownloadStatus.Error;
            task.ErrorMessage = ex.Message;
            bool isTransientIo = ex is IOException ioEx &&
                                 ex is not FileNotFoundException &&
                                 ex is not DirectoryNotFoundException &&
                                 ioEx.HResult is not (unchecked((int)0x80070070)) and not (unchecked((int)0x80070027));
            bool transient = ex is TimeoutException or OperationCanceledException or System.Net.Sockets.SocketException ||
                isTransientIo ||
                ex is HttpRequestException http && (http.StatusCode == null || (int)http.StatusCode is 408 or 429 or >= 500);
            task.ResumeOnRestart = transient;
            task.RetryCount++;
            task.RetryAfterUtc = transient ? DateTime.UtcNow.AddSeconds(Math.Min(60, task.RetryCount * 5)) : null;
            task.SpeedBytesPerSec = 0;
            task.TimeRemaining = null;
            AppLogger.Error("QUEUE", $"Task failed | Id={task.Id} | File='{task.FileName}' | Transient={transient} | Retry={task.RetryCount} | Url='{AppLogger.SanitizeUrl(task.Url)}'", ex);
            TaskUpdated?.Invoke(this, task);
        }
        finally
        {
            lock (_lock)
            {
                task.TransferLimiter = null;
                task.Downloader?.Dispose(); task.Downloader = null;
                task.HlsEngine?.Dispose(); task.HlsEngine = null;
                task.YtDlpEngine?.Dispose(); task.YtDlpEngine = null;
                task.UniversalVideoEngine?.Dispose(); task.UniversalVideoEngine = null;
                _running.Remove(task.Id);
                if (_pauseRequested.Contains(task.Id)) task.Status = DownloadStatus.Paused;
                _pauseRequested.Remove(task.Id);
                if (_restartRequested.Remove(task.Id) && Tasks.Contains(task)) task.Status = DownloadStatus.Queued;
            }
            SaveQueue();
            TriggerScheduler();
        }
    }

    private async Task RecoverPublicationAsync(DownloadTask task)
    {
        string output = task.ReadyOutput!;
        if (!File.Exists(output))
        {
            if (!File.Exists(task.FullPath) || string.IsNullOrWhiteSpace(task.ActualChecksum) ||
                !string.Equals(task.ActualChecksum,
                    await ChecksumHelper.ComputeHashAsync(task.FullPath, task.ChecksumType ?? "SHA256").ConfigureAwait(false),
                    StringComparison.OrdinalIgnoreCase))
                throw new IOException("The verified download could not be located.");
        }
        lock (_lock)
        {
            if (_pauseRequested.Contains(task.Id) || !Tasks.Contains(task)) return;
            if (File.Exists(output))
            {
                ReserveFinalName(task);
                RecoveryStore.SaveTask(task);
                MoveFileWithRetry(output, task.FullPath);
            }
            task.ReadyOutput = null;
            task.Status = DownloadStatus.Completed;
            task.ResumeOnRestart = false;
            task.RetryAfterUtc = null;
        }
        SaveQueue();
        AppLogger.Info("QUEUE", $"Recovered completed publication | Id={task.Id} | Path='{task.FullPath}'");
        TaskCompleted?.Invoke(this, task);
        TaskUpdated?.Invoke(this, task);
    }

    private static void MoveFileWithRetry(string source, string destination)
    {
        for (int attempt = 1; attempt <= 5; attempt++)
        {
            try
            {
                File.Move(source, destination, overwrite: false);
                return;
            }
            catch (IOException) when (attempt < 5)
            {
                AppLogger.Warn("IO", $"File lock during finalize rename (attempt {attempt}/5), retrying | '{Path.GetFileName(source)}' -> '{Path.GetFileName(destination)}'");
                Thread.Sleep(attempt * 200);
            }
            catch (UnauthorizedAccessException) when (attempt < 5)
            {
                AppLogger.Warn("IO", $"Temporary access lock during finalize rename (attempt {attempt}/5), retrying | '{Path.GetFileName(source)}' -> '{Path.GetFileName(destination)}'");
                Thread.Sleep(attempt * 200);
            }
        }
    }

    private void ReserveFinalName(DownloadTask task)
    {
        string stem = Path.GetFileNameWithoutExtension(task.FileName);
        string extension = Path.GetExtension(task.FileName);
        for (int suffix = 2; File.Exists(task.FullPath) || Directory.Exists(task.FullPath) ||
            Tasks.Any(other => other != task && string.Equals(other.FullPath, task.FullPath, StringComparison.OrdinalIgnoreCase));
            suffix++)
            task.FileName = $"{stem} ({suffix}){extension}";
    }

    private static readonly JsonSerializerOptions QueueJson = CreateQueueJson();

    private static JsonSerializerOptions CreateQueueJson()
    {
        var resolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(type =>
        {
            if (type.Type != typeof(DownloadTask)) return;
            foreach (var property in type.Properties)
            {
                if (property.Name is nameof(DownloadTask.Cookies) or nameof(DownloadTask.CustomHeaders) or
                    nameof(DownloadTask.FallbackStreamUrl) or nameof(DownloadTask.ErrorMessage))
                    property.ShouldSerialize = (_, _) => false;
            }
        });
        return new JsonSerializerOptions { WriteIndented = true, TypeInfoResolver = resolver };
    }

    public void SaveQueue()
    {
        try
        {
            lock (_lock)
            {
                if (!Directory.Exists(AppDataFolder))
                {
                    Directory.CreateDirectory(AppDataFolder);
                }

                var list = Tasks.ToList();
                foreach (var task in list) {
                    task.RecoveryFilePath ??= RecoveryStore.PathFor(_settingsManager.Current.MetadataDirectory, task.Id);
                    RecoveryStore.SaveTask(task);
                }
                string json = JsonSerializer.Serialize(list, QueueJson);
                byte[] index = System.Text.Encoding.UTF8.GetBytes(json);
                RecoveryStore.AtomicWrite(QueueFile, index);
                if (_rewriteLegacyQueueBackup)
                {
                    RecoveryStore.AtomicWrite(QueueFile, index);
                    _rewriteLegacyQueueBackup = false;
                }
            }
        }
        catch { }
    }

    private bool PauseWasRequested(DownloadTask task)
    { lock (_lock) return _pauseRequested.Contains(task.Id); }

    private string ResolveArchiveDestination(DownloadTask task, string? suggestedName)
    {
        lock (_lock)
        {
            task.ResolveArchiveDestination = false;
            if (!string.IsNullOrWhiteSpace(suggestedName) &&
                CategoryDetector.FromExtension(Path.GetExtension(suggestedName)) is DownloadCategory.Compressed or DownloadCategory.Programs or DownloadCategory.Documents)
            {
                var category = CategoryDetector.FromExtension(Path.GetExtension(suggestedName));
                string folder = _settingsManager.GetDirectoryForCategory(category);
                string name = SegmentedDownloader.CleanFileName(suggestedName);
                string stem = Path.GetFileNameWithoutExtension(name);
                string extension = Path.GetExtension(name);
                for (int suffix = 2; DestinationTaken(Path.Combine(folder, name)); suffix++)
                    name = $"{stem} ({suffix}){extension}";
                task.Category = category;
                task.FileName = name;
                task.SaveDirectory = folder;
            }
            RecoveryStore.SaveTask(task);
            if (task.Downloader != null) task.Downloader.DestinationNameHint = task.FileName;
            return task.WorkingPath;
        }

        bool DestinationTaken(string path) => File.Exists(path) || Directory.Exists(path) ||
            Tasks.Any(other => other != task && string.Equals(other.FullPath, path, StringComparison.OrdinalIgnoreCase));
    }

    private async Task CheckpointLoopAsync()
    {
        while (!_lifetime.IsCancellationRequested) {
            try {
                await Task.Delay(2000, _lifetime.Token).ConfigureAwait(false);
                List<DownloadTask> active;
                lock (_lock) active = Tasks.Where(t => _running.Contains(t.Id)).ToList();
                foreach (var task in active) RecoveryStore.SaveTask(task);
            } catch (OperationCanceledException) { break; }
              catch (Exception error) { System.Diagnostics.Debug.WriteLine(error.Message); }
        }
    }

    public void ChangeMetadataDirectory(string directory)
    {
        directory = Path.GetFullPath(directory);
        PrivateStorage.EnsureDirectory(directory);
        string test = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".write-test");
        using (var probe = new FileStream(test, FileMode.CreateNew, FileAccess.Write, FileShare.None)) probe.Flush(true);
        File.Delete(test);
        lock (_lock) {
            var settings = _settingsManager.Current;
            settings.KnownMetadataDirectories.Add(settings.MetadataDirectory);
            settings.KnownMetadataDirectories = settings.KnownMetadataDirectories.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            settings.MetadataDirectory = directory;
            _settingsManager.Save();
            foreach (var task in Tasks) {
                string target = RecoveryStore.PathFor(directory, task.Id);
                if (task.RecoveryFilePath != null) RecoveryStore.Move(task.RecoveryFilePath, target);
                task.RecoveryFilePath = target;
                RecoveryStore.SaveTask(task);
            }
        }
        SaveQueue();
    }

    private bool _rewriteLegacyQueueBackup = true;

    private void LoadQueue()
    {
        var loaded = new List<DownloadTask>();
        foreach (string candidate in new[] { QueueFile, QueueFile + ".bak" }) {
            try { if (File.Exists(candidate)) { loaded = JsonSerializer.Deserialize<List<DownloadTask>>(File.ReadAllText(candidate)) ?? new(); break; } }
            catch { }
        }
        var directories = _settingsManager.Current.KnownMetadataDirectories
            .Append(_settingsManager.Current.MetadataDirectory)
            .Concat(loaded.Where(t => t.RecoveryFilePath != null).Select(t => Path.GetDirectoryName(t.RecoveryFilePath!)!));
        var byId = loaded.GroupBy(t => t.Id).ToDictionary(g => g.Key, g => g.First());
        foreach (var record in RecoveryStore.Scan(directories).OrderBy(r => r.WrittenUtc)) byId[record.Task.Id] = record.Task;
        foreach (var item in byId.Values.OrderByDescending(t => t.DateAdded)) {
            bool interrupted = item.ReadyOutput != null || item.Status is DownloadStatus.Downloading or DownloadStatus.Connecting or DownloadStatus.Queued or DownloadStatus.Assembling or DownloadStatus.Verifying ||
                item.ResumeOnRestart && item.Status is DownloadStatus.Error or DownloadStatus.Paused;
            if (interrupted) {
                item.Status = _settingsManager.Current.ResumeInterruptedDownloads ? DownloadStatus.Queued : DownloadStatus.Paused;
                item.ResumeOnRestart = true;
            }
            item.RecoveryFilePath ??= RecoveryStore.PathFor(_settingsManager.Current.MetadataDirectory, item.Id);
            string legacy = Path.Combine(Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\", "Temp", "IDMLite");
            if (Path.GetDirectoryName(item.RecoveryFilePath)?.TrimEnd('\\').Equals(legacy, StringComparison.OrdinalIgnoreCase) == true)
            {
                string destination = RecoveryStore.PathFor(_settingsManager.Current.MetadataDirectory, item.Id);
                RecoveryStore.Move(item.RecoveryFilePath, destination);
                item.RecoveryFilePath = destination;
            }
            Tasks.Add(item);
        }
    }

    public void Dispose()
    {
        _lifetime.Cancel();
        List<DownloadTask> interrupted;
        lock (_lock) interrupted = Tasks.Where(t => t.Status is DownloadStatus.Downloading or DownloadStatus.Connecting or DownloadStatus.Queued or DownloadStatus.Assembling or DownloadStatus.Verifying).ToList();
        PauseAll();
        foreach (var task in interrupted) task.ResumeOnRestart = true;
        SaveQueue();
    }
}
