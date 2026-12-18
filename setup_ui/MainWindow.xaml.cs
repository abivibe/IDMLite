using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Win32;

namespace IDMLite.SetupLauncher;

public partial class MainWindow : Window
{
    private int _currentPage;
    private SetupLangItem _lang = SetupLocalization.Languages[0];
    private SetupLocalization.Strings _str = SetupLocalization.Get("tr");
    private bool _isInstalling;
    private bool _installFailed;
    private readonly List<DetectedBrowser> _detectedBrowsers;
    private readonly Grid[] _pages;
    private readonly TranslateTransform[] _pageTransforms;

    public MainWindow(string[] args)
    {
        InitializeComponent();

        _pages = [PageWelcome, PageLocation, PageOptions, PageInstalling, PageFinished];
        _pageTransforms = [TxPage0, TxPage1, TxPage2, TxPage3, TxPage4];
        _detectedBrowsers = BrowserDetector.DetectInstalledBrowsers();
        ChkBrowserExt.Visibility = _detectedBrowsers.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ChkBrowserExt.IsChecked = _detectedBrowsers.Count > 0;

        // Populate all 11 supported languages into the ComboBox
        CmbLanguage.ItemsSource = SetupLocalization.Languages;
        string osLang = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.ToLowerInvariant();
        var detected = SetupLocalization.Languages.FirstOrDefault(l => l.Code == osLang)
            ?? SetupLocalization.Languages.First(l => l.Code == "en");
        CmbLanguage.SelectedItem = detected;
        _lang = detected;
        _str = SetupLocalization.Get(_lang.Code);

        // Default install directory matching Inno Setup ({autopf}\IDMLite)
        TxtInstallDir.Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "IDMLite");

        ApplyLocalization();
        UpdateDiskSpace();
        UpdateTopBarProgress(0, animate: false);
        UpdateFooterButtons();

        // Optional preview flags (--preview-page N [--preview-lang code])
        int langIdx = Array.FindIndex(args, a => a.Equals("--preview-lang", StringComparison.OrdinalIgnoreCase));
        if (langIdx >= 0 && langIdx + 1 < args.Length)
        {
            var found = SetupLocalization.Languages.FirstOrDefault(l => l.Code.Equals(args[langIdx + 1], StringComparison.OrdinalIgnoreCase));
            if (found != null)
            {
                CmbLanguage.SelectedItem = found;
                _lang = found;
                _str = SetupLocalization.Get(_lang.Code);
                ApplyLocalization();
                UpdateDiskSpace();
            }
        }

        int previewIdx = Array.FindIndex(args, a => a.Equals("--preview-page", StringComparison.OrdinalIgnoreCase));
        if (previewIdx >= 0 && previewIdx + 1 < args.Length && int.TryParse(args[previewIdx + 1], out int targetPage))
        {
            targetPage = Math.Clamp(targetPage, 0, _pages.Length - 1);
            if (targetPage == 3)
            {
                PrgInstall.Value = 64;
                TxtInstallPercent.Text = "64%";
                TxtInstallStatus.Text = _str.PhaseInstalling;
            }
            JumpToPageImmediate(targetPage);
        }
    }

    private void JumpToPageImmediate(int pageIndex)
    {
        for (int i = 0; i < _pages.Length; i++)
        {
            _pages[i].Visibility = i == pageIndex ? Visibility.Visible : Visibility.Collapsed;
            _pages[i].Opacity = i == pageIndex ? 1 : 0;
            _pageTransforms[i].X = 0;
        }
        _currentPage = pageIndex;
        UpdateTopBarProgress(pageIndex, animate: false);
        UpdateFooterButtons();
    }

    private void CmbLanguage_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CmbLanguage.SelectedItem is not SetupLangItem chosen) return;
        _lang = chosen;
        _str = SetupLocalization.Get(_lang.Code);
        ApplyLocalization();
        UpdateDiskSpace();
        UpdateFooterButtons();
    }

    private void ApplyLocalization()
    {
        var s = _str;
        Title = $"{s.WindowTitle} v1.0.4";
        TxtTitleBar.Text = s.WindowTitle;
        PageHost.FlowDirection = _lang.IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

        TxtWelcomeHeading.Text = s.WelcomeTitle;
        TxtWelcomeDesc.Text = s.WelcomeBody;
        TxtWelcomeHint.Text = s.WelcomeHint;
        TxtLangLabel.Text = s.LanguageLabel;

        TxtLocHeading.Text = s.LocTitle;
        TxtLocDesc.Text = s.LocBody;
        TxtLocLabel.Text = s.LocLabel;
        BtnBrowse.Content = s.Browse;
        TxtSpaceRequired.Text = s.SpaceRequired;

        TxtOptHeading.Text = s.TasksTitle;
        TxtOptDesc.Text = s.TasksBody;
        TxtOptStartupTitle.Text = s.TaskStartup;
        TxtOptStartupDesc.Text = s.TaskStartupSub;
        TxtOptDesktopTitle.Text = s.TaskDesktop;
        TxtOptDesktopDesc.Text = s.TaskDesktopSub;
        TxtOptBrowserExtTitle.Text = s.TaskBrowserExt;
        string browserList = string.Join(", ", _detectedBrowsers.Select(b => b.Name));
        TxtOptBrowserExtDesc.Text = string.Format(CultureInfo.CurrentCulture, s.TaskBrowserExtSubFmt, browserList);
        TxtSummaryPrefix.Text = s.SummaryDirLabel;
        TxtSummaryPath.Text = TxtInstallDir.Text.Trim();

        TxtInstallHeading.Text = s.InstallTitle;
        if (!_isInstalling && !_installFailed) TxtInstallStatus.Text = s.PhaseExtracting;

        TxtDoneHeading.Text = s.DoneTitle;
        TxtDoneDesc.Text = s.DoneBody;
        TxtDoneLaunch.Text = s.DoneLaunch;
        TxtDoneOpenDir.Text = s.DoneOpenFolder;

        BtnBack.Content = s.BtnBack;
        BtnCancel.Content = s.BtnCancel;
    }

    private void UpdateDiskSpace()
    {
        try
        {
            string? root = Path.GetPathRoot(TxtInstallDir.Text.Trim());
            if (!string.IsNullOrWhiteSpace(root))
            {
                var drive = new DriveInfo(root);
                if (drive.IsReady)
                {
                    double gb = drive.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0);
                    TxtSpaceAvailable.Text = string.Format(CultureInfo.CurrentCulture, _str.SpaceAvailableFmt, gb);
                    return;
                }
            }
        }
        catch { }
        TxtSpaceAvailable.Text = "";
    }

    private void TxtInstallDir_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsLoaded) return;
        UpdateDiskSpace();
        TxtSummaryPath.Text = TxtInstallDir.Text.Trim();
    }

    private void UpdateTopBarProgress(int stepIndex, bool animate)
    {
        double totalWidth = Width - 2;
        double targetWidth = totalWidth * ((stepIndex + 1) / 5.0);
        if (animate)
        {
            var anim = new DoubleAnimation
            {
                To = targetWidth,
                Duration = TimeSpan.FromMilliseconds(280),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            TopAccentBar.BeginAnimation(WidthProperty, anim);
        }
        else
        {
            TopAccentBar.BeginAnimation(WidthProperty, null);
            TopAccentBar.Width = targetWidth;
        }
    }

    private void UpdateFooterButtons()
    {
        var s = _str;

        if (_currentPage == 0)
        {
            BtnBack.Visibility = Visibility.Collapsed;
            BtnNext.Visibility = Visibility.Visible;
            BtnNext.IsEnabled = true;
            BtnNext.Content = s.BtnNext;
            BtnNext.Margin = new Thickness(0, 0, 8, 0);
            BtnCancel.Visibility = Visibility.Visible;
            BtnCancel.IsEnabled = true;
        }
        else if (_currentPage == 1)
        {
            BtnBack.Visibility = Visibility.Visible;
            BtnBack.IsEnabled = true;
            BtnNext.Visibility = Visibility.Visible;
            BtnNext.IsEnabled = true;
            BtnNext.Content = s.BtnNext;
            BtnNext.Margin = new Thickness(0, 0, 8, 0);
            BtnCancel.Visibility = Visibility.Visible;
            BtnCancel.IsEnabled = true;
        }
        else if (_currentPage == 2)
        {
            TxtSummaryPath.Text = TxtInstallDir.Text.Trim();
            BtnBack.Visibility = Visibility.Visible;
            BtnBack.IsEnabled = true;
            BtnNext.Visibility = Visibility.Visible;
            BtnNext.IsEnabled = true;
            BtnNext.Content = s.BtnInstall;
            BtnNext.Margin = new Thickness(0, 0, 8, 0);
            BtnCancel.Visibility = Visibility.Visible;
            BtnCancel.IsEnabled = true;
        }
        else if (_currentPage == 3)
        {
            BtnBack.Visibility = _installFailed ? Visibility.Visible : Visibility.Collapsed;
            BtnBack.IsEnabled = _installFailed;
            BtnNext.Visibility = _installFailed ? Visibility.Visible : Visibility.Collapsed;
            BtnNext.IsEnabled = _installFailed;
            BtnNext.Content = s.BtnRetry;
            BtnNext.Margin = new Thickness(0, 0, 8, 0);
            BtnCancel.Visibility = _installFailed ? Visibility.Visible : Visibility.Collapsed;
            BtnCancel.IsEnabled = _installFailed;
        }
        else if (_currentPage == 4)
        {
            BtnBack.Visibility = Visibility.Collapsed;
            BtnCancel.Visibility = Visibility.Collapsed;
            BtnNext.Visibility = Visibility.Visible;
            BtnNext.IsEnabled = true;
            BtnNext.Content = s.BtnFinish;
            BtnNext.Margin = new Thickness(0);
        }
    }

    /// <summary>
    /// Smooth in-place Fade-Left page transition.
    /// </summary>
    private void TransitionToPage(int nextPage)
    {
        if (nextPage == _currentPage || nextPage < 0 || nextPage >= _pages.Length) return;

        int prevIndex = _currentPage;
        _currentPage = nextPage;

        Grid outgoing = _pages[prevIndex];
        TranslateTransform outTx = _pageTransforms[prevIndex];
        Grid incoming = _pages[nextPage];
        TranslateTransform inTx = _pageTransforms[nextPage];

        var easeOut = new CubicEase { EasingMode = EasingMode.EaseOut };
        var easeInOut = new CubicEase { EasingMode = EasingMode.EaseInOut };

        // Outgoing: Fade-Left exit (0 -> -28px, opacity 1 -> 0)
        var outSlide = new DoubleAnimation
        {
            From = 0,
            To = -28,
            Duration = TimeSpan.FromMilliseconds(180),
            EasingFunction = easeInOut
        };
        var outFade = new DoubleAnimation
        {
            From = 1,
            To = 0,
            Duration = TimeSpan.FromMilliseconds(160)
        };
        outFade.Completed += (_, _) =>
        {
            if (_currentPage != prevIndex)
            {
                outgoing.Visibility = Visibility.Collapsed;
                outTx.BeginAnimation(TranslateTransform.XProperty, null);
                outTx.X = 0;
            }
        };
        outTx.BeginAnimation(TranslateTransform.XProperty, outSlide);
        outgoing.BeginAnimation(OpacityProperty, outFade);

        // Incoming: Fade-Left enter (+38px -> 0, opacity 0 -> 1)
        incoming.Visibility = Visibility.Visible;
        incoming.Opacity = 0;
        inTx.BeginAnimation(TranslateTransform.XProperty, null);
        inTx.X = 38;

        var inSlide = new DoubleAnimation
        {
            From = 38,
            To = 0,
            Duration = TimeSpan.FromMilliseconds(280),
            EasingFunction = easeOut
        };
        var inFade = new DoubleAnimation
        {
            From = 0,
            To = 1,
            Duration = TimeSpan.FromMilliseconds(240),
            EasingFunction = easeOut
        };
        inTx.BeginAnimation(TranslateTransform.XProperty, inSlide);
        incoming.BeginAnimation(OpacityProperty, inFade);

        UpdateTopBarProgress(nextPage, animate: true);
        UpdateFooterButtons();
    }

    private void BtnBrowse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = _str.BrowseDialogTitle,
            InitialDirectory = Directory.Exists(TxtInstallDir.Text)
                ? TxtInstallDir.Text
                : Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)
        };
        if (dialog.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            string chosen = dialog.FolderName.TrimEnd('\\');
            if (!chosen.EndsWith("IDMLite", StringComparison.OrdinalIgnoreCase))
            {
                chosen = Path.Combine(chosen, "IDMLite");
            }
            TxtInstallDir.Text = chosen;
        }
    }

    private void BtnBack_Click(object sender, RoutedEventArgs e)
    {
        if (_isInstalling) return;
        if (_currentPage == 3 && _installFailed)
        {
            _installFailed = false;
            PnlInstallError.Visibility = Visibility.Collapsed;
            TransitionToPage(2);
            return;
        }
        if (_currentPage > 0)
        {
            TransitionToPage(_currentPage - 1);
        }
    }

    private async void BtnNext_Click(object sender, RoutedEventArgs e)
    {
        if (_isInstalling) return;

        if (_currentPage == 0)
        {
            TransitionToPage(1);
        }
        else if (_currentPage == 1)
        {
            if (string.IsNullOrWhiteSpace(TxtInstallDir.Text))
            {
                MessageBox.Show(_str.InvalidDirMsg, "IDMLite", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            TransitionToPage(2);
        }
        else if (_currentPage == 2)
        {
            TransitionToPage(3);
            await RunEmbeddedSilentInstallAsync();
        }
        else if (_currentPage == 3 && _installFailed)
        {
            await RunEmbeddedSilentInstallAsync();
        }
        else if (_currentPage == 4)
        {
            FinishAndLaunch();
        }
    }

    private async Task RunEmbeddedSilentInstallAsync()
    {
        _isInstalling = true;
        _installFailed = false;
        PnlInstallError.Visibility = Visibility.Collapsed;
        BtnClose.IsEnabled = false;
        UpdateFooterButtons();

        string installDir = TxtInstallDir.Text.Trim();
        var tasks = new List<string>();
        if (ChkDesktop.IsChecked == true) tasks.Add("desktopicon");
        if (ChkStartup.IsChecked == true) tasks.Add("startupicon");

        string? payloadPath = null;
        using var progressCts = new CancellationTokenSource();

        try
        {
            SetInstallProgress(4, _str.PhaseClosing);
            await CloseRunningIdmLiteAsync();

            SetInstallProgress(8, _str.PhaseExtracting);
            var extractProgress = new Progress<double>(ratio =>
            {
                SetInstallProgress(8 + ratio * 22, _str.PhaseExtracting);
            });
            payloadPath = await App.ExtractEmbeddedPayloadAsync(extractProgress);

            SetInstallProgress(32, _str.PhaseInstalling);

            var psi = new ProcessStartInfo
            {
                FileName = payloadPath,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("/VERYSILENT");
            psi.ArgumentList.Add("/SUPPRESSMSGBOXES");
            psi.ArgumentList.Add("/NORESTART");
            psi.ArgumentList.Add("/SP-");
            psi.ArgumentList.Add("/CLOSEAPPLICATIONS");
            psi.ArgumentList.Add("/FORCECLOSEAPPLICATIONS");
            psi.ArgumentList.Add($"/LANG={_lang.InnoLang}");
            psi.ArgumentList.Add($"/DIR={installDir}");
            psi.ArgumentList.Add($"/TASKS={string.Join(",", tasks)}");

            using var proc = Process.Start(psi)
                ?? throw new InvalidOperationException(_str.InstallStartFail);

            var progressPump = Task.Run(async () =>
            {
                double current = 32;
                int ticks = 0;
                while (!progressCts.Token.IsCancellationRequested && !proc.HasExited)
                {
                    await Task.Delay(220, progressCts.Token);
                    ticks++;
                    current += (94 - current) * 0.075;
                    string status = ticks switch
                    {
                        < 12 => _str.PhaseInstalling,
                        < 28 => _str.PhaseEngines,
                        < 42 => _str.PhaseBrowser,
                        _ => _str.PhaseFinalizing
                    };
                    Dispatcher.Invoke(() => SetInstallProgress(current, status));
                }
            }, progressCts.Token);

            await proc.WaitForExitAsync();
            progressCts.Cancel();
            try { await progressPump; } catch { }

            if (proc.ExitCode != 0)
            {
                throw new InvalidOperationException(string.Format(_str.InstallExitFailFmt, proc.ExitCode));
            }

            if (ChkBrowserExt.IsChecked == true && _detectedBrowsers.Count > 0)
            {
                SetInstallProgress(96, _str.PhaseBrowser);
                await BrowserDetector.RunExtensionSetupCmdAsync(installDir, _detectedBrowsers);
            }

            SetInstallProgress(100, _str.PhaseDone);
            await Task.Delay(300);

            _isInstalling = false;
            BtnClose.IsEnabled = true;
            TransitionToPage(4);
        }
        catch (Exception ex)
        {
            _isInstalling = false;
            _installFailed = true;
            BtnClose.IsEnabled = true;
            TxtInstallStatus.Text = _str.InstallErrorHeader;
            TxtInstallError.Text = ex.Message;
            PnlInstallError.Visibility = Visibility.Visible;
            UpdateFooterButtons();
        }
        finally
        {
            App.CleanupPayload(payloadPath);
        }
    }

    private void SetInstallProgress(double percent, string statusText)
    {
        double clamped = Math.Clamp(percent, 0, 100);
        var barAnim = new DoubleAnimation
        {
            To = clamped,
            Duration = TimeSpan.FromMilliseconds(200),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        PrgInstall.BeginAnimation(System.Windows.Controls.Primitives.RangeBase.ValueProperty, barAnim);
        TxtInstallPercent.Text = $"{(int)Math.Round(clamped)}%";
        TxtInstallStatus.Text = statusText;
    }

    private static async Task CloseRunningIdmLiteAsync()
    {
        try
        {
            foreach (string name in new[] { "IDMLite", "idm_social_engine" })
            {
                foreach (var proc in Process.GetProcessesByName(name))
                {
                    try
                    {
                        proc.CloseMainWindow();
                        if (!proc.WaitForExit(1500))
                        {
                            proc.Kill(entireProcessTree: true);
                        }
                    }
                    catch { }
                    finally { proc.Dispose(); }
                }
            }
            await Task.Delay(250);
        }
        catch { }
    }

    private void FinishAndLaunch()
    {
        string installDir = TxtInstallDir.Text.Trim();
        string exePath = Path.Combine(installDir, "IDMLite.exe");

        if (ChkOpenFolder.IsChecked == true && Directory.Exists(installDir))
        {
            try { Process.Start(new ProcessStartInfo("explorer.exe", installDir) { UseShellExecute = true }); } catch { }
        }

        if (ChkLaunchApp.IsChecked == true && File.Exists(exePath))
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = exePath,
                    WorkingDirectory = installDir,
                    UseShellExecute = true
                });
            }
            catch { }
        }

        Close();
    }

    private void BtnMinimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void BtnCancel_Click(object sender, RoutedEventArgs e) => BtnClose_Click(sender, e);

    private void BtnClose_Click(object sender, RoutedEventArgs e)
    {
        if (_isInstalling) return;
        Close();
    }
}
