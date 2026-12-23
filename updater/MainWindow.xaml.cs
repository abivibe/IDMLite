using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Windows;
using System.Windows.Media.Animation;
using IDMLite.Core;
using IDMLite.Core.Services;
using IDMLite.Services;

namespace IDMLite.Updater;

public partial class MainWindow : Window
{
    private readonly string[] _args;
    private string _installDir = string.Empty;
    private string _downloadUrl = string.Empty;
    private string _targetVersion = string.Empty;
    private string _sha256Url = string.Empty;
    private int _parentPid = 0;
    private bool _previewMode = false;
    private bool _previewCompleted = false;
    private bool _isBusy = false;

    public MainWindow(string[] args)
    {
        InitializeComponent();
        _args = args;
        ParseArgs(args);

        Loaded += MainWindow_Loaded;
    }

    private void ParseArgs(string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i].ToLowerInvariant())
            {
                case "--install-dir" when i + 1 < args.Length:
                    _installDir = args[++i].Trim('"');
                    break;
                case "--download-url" when i + 1 < args.Length:
                    _downloadUrl = args[++i].Trim('"');
                    break;
                case "--version" when i + 1 < args.Length:
                    _targetVersion = args[++i].Trim('"');
                    break;
                case "--sha256-url" when i + 1 < args.Length:
                    _sha256Url = args[++i].Trim('"');
                    break;
                case "--parent-pid" when i + 1 < args.Length && int.TryParse(args[++i], out int pid):
                    _parentPid = pid;
                    break;
                case "--preview":
                    _previewMode = true;
                    break;
                case "--preview-completed":
                    _previewMode = true;
                    _previewCompleted = true;
                    break;
            }
        }

        if (string.IsNullOrWhiteSpace(_installDir))
        {
            string programFilesDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "IDMLite");
            _installDir = Directory.Exists(programFilesDir) ? programFilesDir : AppContext.BaseDirectory.TrimEnd('\\', '/');
        }

        if (!string.IsNullOrWhiteSpace(_targetVersion))
        {
            TxtVersionBadge.Text = $"v{_targetVersion}";
        }
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        var loc = LocalizationManager.Instance;
        if (_previewMode)
        {
            if (_previewCompleted)
            {
                ShowCompletedScreen();
            }
            else
            {
                LblStatus.Content = string.Format(loc.Get("Str_UpdaterDownloading", "Güncelleme indiriliyor... %{0}"), 64);
                PrgHorizontal.Value = 64;
                TxtVersionBadge.Text = "v1.0.4.1";
            }
            return;
        }

        await RunUpdatePipelineAsync();
    }

    private async Task RunUpdatePipelineAsync()
    {
        var loc = LocalizationManager.Instance;
        _isBusy = true;
        BtnClose.IsEnabled = false;

        string? downloadedInstaller = null;

        try
        {
            // Step 1: Resolve release info from GitHub if not passed via args
            if (string.IsNullOrWhiteSpace(_downloadUrl))
            {
                SetStage(loc.Get("Str_UpdaterChecking", "Güncellemeler kontrol ediliyor..."), 8);
                var currentVer = GitHubUpdateService.GetCurrentAppVersion(typeof(MainWindow).Assembly);
                var update = await GitHubUpdateService.CheckForUpdateAsync(currentVer);
                if (update == null)
                {
                    ShowMessageScreen(loc.Get("Str_UpdaterUpToDate", "IDMLite zaten en güncel sürümde."));
                    return;
                }

                // If running directly from inside installDir, self-stage to %TEMP% so Inno Setup can overwrite installDir cleanly
                string currentExeDir = AppContext.BaseDirectory.TrimEnd('\\', '/');
                if (string.Equals(Path.GetFullPath(currentExeDir), Path.GetFullPath(_installDir), StringComparison.OrdinalIgnoreCase))
                {
                    if (GitHubUpdateService.LaunchStagedUpdater(currentExeDir, update, Environment.ProcessId))
                    {
                        _isBusy = false;
                        Application.Current.Shutdown();
                        return;
                    }
                }

                _downloadUrl = update.InstallerUrl;
                _targetVersion = update.LatestVersion.ToString();
                _sha256Url = update.Sha256AssetUrl ?? string.Empty;
                TxtVersionBadge.Text = $"v{_targetVersion}";
            }

            if (!GitHubUpdateService.IsTrustedGitHubUrl(_downloadUrl))
            {
                throw new InvalidOperationException("Güvenilmeyen güncelleme adresi.");
            }

            // Step 2: Close IDMLite and related system processes
            SetStage(loc.Get("Str_UpdaterClosing", "IDMLite süreçleri kapatılıyor..."), 15);
            await Task.Run(CloseRunningIdmLiteProcesses);

            // Step 3: Download latest release installer from GitHub
            string tempDir = Path.Combine(Path.GetTempPath(), "IDMLite_UpdatePkg");
            Directory.CreateDirectory(tempDir);
            string fileName = $"IDMLite_Setup_v{(_targetVersion.Length > 0 ? _targetVersion : "latest")}.exe";
            downloadedInstaller = Path.Combine(tempDir, fileName);
            if (File.Exists(downloadedInstaller))
            {
                try { File.Delete(downloadedInstaller); } catch { }
            }

            SetStage(string.Format(loc.Get("Str_UpdaterDownloading", "Güncelleme indiriliyor... %{0}"), 0), 15);
            await DownloadInstallerAsync(_downloadUrl, downloadedInstaller, percent =>
            {
                Dispatcher.Invoke(() =>
                {
                    LblStatus.Content = string.Format(loc.Get("Str_UpdaterDownloading", "Güncelleme indiriliyor... %{0}"), percent);
                    PrgHorizontal.Value = 15 + (percent * 0.65); // 15% -> 80%
                });
            });

            // Step 4: Verify SHA-256 if published alongside release
            if (!string.IsNullOrWhiteSpace(_sha256Url))
            {
                SetStage(loc.Get("Str_UpdaterVerifying", "Kurulum dosyası doğrulanıyor..."), 84);
                string? expectedHash = await GitHubUpdateService.FetchExpectedSha256Async(_sha256Url);
                if (!string.IsNullOrWhiteSpace(expectedHash))
                {
                    string actualHash = await ChecksumHelper.ComputeHashAsync(downloadedInstaller, "SHA256");
                    if (!string.Equals(actualHash.Trim(), expectedHash.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidOperationException("SHA-256 doğrulaması başarısız oldu.");
                    }
                }
            }

            // Step 5: Custom Silent Installation via Inno Setup
            SetStage(loc.Get("Str_UpdaterInstalling", "Yeni sürüm sessiz olarak kuruluyor..."), 90);
            await RunSilentInstallerAsync(downloadedInstaller, _installDir);

            PrgHorizontal.Value = 100;
            ShowCompletedScreen();
        }
        catch (Exception ex)
        {
            ShowMessageScreen(string.Format(loc.Get("Str_UpdaterFailed", "Güncelleme başarısız oldu: {0}"), ex.Message));
        }
        finally
        {
            _isBusy = false;
            BtnClose.IsEnabled = true;
            if (!string.IsNullOrWhiteSpace(downloadedInstaller) && File.Exists(downloadedInstaller))
            {
                try { File.Delete(downloadedInstaller); } catch { }
            }
        }
    }

    private void SetStage(string message, double progress)
    {
        Dispatcher.Invoke(() =>
        {
            LblStatus.Content = message;
            PrgHorizontal.Value = progress;
        });
    }

    private void CloseRunningIdmLiteProcesses()
    {
        // Wait briefly for graceful parent exit
        if (_parentPid > 0)
        {
            try
            {
                using var parent = Process.GetProcessById(_parentPid);
                parent.WaitForExit(3500);
            }
            catch { }
        }

        string[] processNames = { "IDMLite", "idm_social_engine", "yt-dlp", "ffmpeg", "ffprobe" };
        int myPid = Environment.ProcessId;
        foreach (string procName in processNames)
        {
            try
            {
                foreach (var proc in Process.GetProcessesByName(procName))
                {
                    using (proc)
                    {
                        if (proc.Id == myPid) continue;
                        try
                        {
                            // For generic tool names (ffmpeg/yt-dlp), only kill instances running from IDMLite's install folder
                            if (procName is "ffmpeg" or "ffprobe" or "yt-dlp")
                            {
                                string? path = proc.MainModule?.FileName;
                                if (string.IsNullOrWhiteSpace(path) || !path.StartsWith(_installDir, StringComparison.OrdinalIgnoreCase))
                                    continue;
                            }
                            proc.Kill(entireProcessTree: true);
                            proc.WaitForExit(2500);
                        }
                        catch { }
                    }
                }
            }
            catch { }
        }
    }

    private static async Task DownloadInstallerAsync(string url, string destinationPath, Action<int> onPercent)
    {
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = true })
        {
            Timeout = TimeSpan.FromMinutes(15)
        };
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("IDMLite-Updater", "1.0.4.1"));

        using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        resp.EnsureSuccessStatusCode();

        long totalBytes = resp.Content.Headers.ContentLength ?? -1;
        await using var source = await resp.Content.ReadAsStreamAsync();
        await using var target = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);

        byte[] buffer = new byte[81920];
        long downloaded = 0;
        int lastPercent = -1;
        int read;
        while ((read = await source.ReadAsync(buffer)) > 0)
        {
            await target.WriteAsync(buffer.AsMemory(0, read));
            downloaded += read;
            if (totalBytes > 0)
            {
                int pct = (int)Math.Clamp(downloaded * 100L / totalBytes, 0, 100);
                if (pct != lastPercent)
                {
                    lastPercent = pct;
                    onPercent(pct);
                }
            }
        }
        onPercent(100);
    }

    private static async Task RunSilentInstallerAsync(string installerPath, string installDir)
    {
        string safeDir = installDir.Replace("\"", "");
        var psi = new ProcessStartInfo
        {
            FileName = installerPath,
            Arguments = $"/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /FORCECLOSEAPPLICATIONS /DIR=\"{safeDir}\"",
            UseShellExecute = true,
            Verb = "runas"
        };

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Kurulum dosyası başlatılamadı.");
        await proc.WaitForExitAsync();
        if (proc.ExitCode != 0)
        {
            throw new InvalidOperationException($"Kurulum hata koduyla sonlandı ({proc.ExitCode}).");
        }
    }

    private void ShowCompletedScreen()
    {
        Dispatcher.Invoke(() =>
        {
            PnlProgress.Visibility = Visibility.Collapsed;
            PnlMessage.Visibility = Visibility.Collapsed;
            PnlCompleted.Opacity = 0;
            PnlCompleted.Visibility = Visibility.Visible;
            PnlCompleted.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)));
            BtnClose.IsEnabled = true;
        });
    }

    private void ShowMessageScreen(string message)
    {
        Dispatcher.Invoke(() =>
        {
            PnlProgress.Visibility = Visibility.Collapsed;
            PnlCompleted.Visibility = Visibility.Collapsed;
            TxtMessageBody.Text = message;
            PnlMessage.Visibility = Visibility.Visible;
            BtnClose.IsEnabled = true;
        });
    }

    private void BtnCompleteOk_Click(object sender, RoutedEventArgs e)
    {
        if (!_previewMode)
        {
            // 1. Restart updated IDMLite
            try
            {
                string exePath = Path.Combine(_installDir, "IDMLite.exe");
                if (File.Exists(exePath))
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = exePath,
                        WorkingDirectory = _installDir,
                        UseShellExecute = true
                    });
                }
            }
            catch { }

            // 2. Automatically open the installation directory in Windows File Explorer
            try
            {
                if (Directory.Exists(_installDir))
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "explorer.exe",
                        Arguments = $"\"{_installDir}\"",
                        UseShellExecute = true
                    });
                }
            }
            catch { }
        }

        Close();
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e)
    {
        if (!_isBusy) Close();
    }
}
