using System.Windows;
using IDMLite.Core.Services;
using IDMLite.Services;

namespace IDMLite.Windows;

public partial class UpdateAvailableDialog : Window
{
    public GitHubReleaseUpdateInfo UpdateInfo { get; }

    public UpdateAvailableDialog(GitHubReleaseUpdateInfo updateInfo)
    {
        InitializeComponent();
        UpdateInfo = updateInfo;

        string currentStr = updateInfo.CurrentVersion.ToString(3);
        string latestStr = updateInfo.LatestVersion.ToString(3);

        TxtCurrentVer.Text = $"v{currentStr}";
        TxtLatestVer.Text = $"v{latestStr}";
        TxtQuestion.Text = string.Format(
            LocalizationManager.Instance.Get("Str_UpdateQuestion", "IDMLite v{0} is available (current version: v{1}). Would you like to update now?"),
            latestStr,
            currentStr);
    }

    private void BtnUpdateNow_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }

    private void BtnLater_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
