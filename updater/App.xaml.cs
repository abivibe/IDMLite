using System.Windows;
using System.Windows.Media;
using IDMLite.Core;
using IDMLite.Services;
using Microsoft.Win32;

namespace IDMLite.Updater;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var settings = new SettingsManager();
        ApplyTheme(settings.Current.Theme);

        LocalizationManager.Instance.SetLanguage(settings.Current.Language);
        foreach (var (k, v) in LocalizationManager.Instance.GetCurrentDictionary())
        {
            Resources[k] = v;
        }

        var win = new MainWindow(e.Args);
        MainWindow = win;
        win.Show();
    }

    private void ApplyTheme(string? theme)
    {
        if (string.IsNullOrWhiteSpace(theme) || theme.Equals("System", StringComparison.OrdinalIgnoreCase))
        {
            theme = IsWindowsDarkMode() ? "Dark" : "Light";
        }

        if (theme.Equals("Light", StringComparison.OrdinalIgnoreCase))
        {
            Resources["WindowBgBrush"] = new SolidColorBrush(Color.FromRgb(0xF4, 0xF6, 0xF9));
            Resources["SidebarBgBrush"] = new SolidColorBrush(Color.FromRgb(0xED, 0xF1, 0xF5));
            Resources["PanelBgBrush"] = new SolidColorBrush(Color.FromRgb(0xFF, 0xFF, 0xFF));
            Resources["CardBgBrush"] = new SolidColorBrush(Color.FromRgb(0xF3, 0xF5, 0xF8));
            Resources["BorderBrush"] = new SolidColorBrush(Color.FromRgb(0xDC, 0xE2, 0xEA));
            Resources["BorderSubtleBrush"] = new SolidColorBrush(Color.FromRgb(0xE8, 0xEC, 0xF2));
            Resources["TextBrush"] = new SolidColorBrush(Color.FromRgb(0x14, 0x19, 0x20));
            Resources["TextSecondaryBrush"] = new SolidColorBrush(Color.FromRgb(0x58, 0x63, 0x75));
            Resources["TextMutedBrush"] = new SolidColorBrush(Color.FromRgb(0x88, 0x93, 0xA5));
            Resources["AccentBrush"] = new SolidColorBrush(Color.FromRgb(0x18, 0xB8, 0x52));
            Resources["PrimaryActionBrush"] = new SolidColorBrush(Color.FromRgb(0x18, 0xB8, 0x52));
            Resources["PrimaryActionHoverBrush"] = new SolidColorBrush(Color.FromRgb(0x15, 0x9E, 0x47));
            Resources["PrimaryActionTextBrush"] = new SolidColorBrush(Colors.White);
            Resources["ProgressTrackBrush"] = new SolidColorBrush(Color.FromRgb(0xE3, 0xE8, 0xEF));
        }
    }

    private static bool IsWindowsDarkMode()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int val) return val == 0;
        }
        catch { }
        return true;
    }
}
