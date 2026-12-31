using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using IDMLite.Core.Services;
using IDMLite.Services;

namespace IDMLite.Windows;

public partial class ReleaseNotesDialog : Window
{
    private readonly CancellationTokenSource _lifetime = new();
    private readonly bool _tr = LocalizationManager.Instance.CurrentLanguage.StartsWith("tr", StringComparison.OrdinalIgnoreCase);
    private string _page;
    public bool ReceivedNotes { get; private set; }

    public ReleaseNotesDialog(Version version, ReleaseSummary? cached)
    {
        InitializeComponent();
        MaxWidth = SystemParameters.WorkArea.Width;
        MaxHeight = SystemParameters.WorkArea.Height;
        Title = _tr ? "IDMLite • Sürüm notları" : "IDMLite • Release notes";
        Status.Text = (_tr ? "Güncelleme tamamlandı" : "Update complete") + $"   /   v{version}";
        Heading.Text = _tr ? "Bu sürümde neler yeni?" : "What’s new in this release?";
        Done.Content = _tr ? "Tamam" : "Done";
        GitHub.Content = _tr ? "GitHub’da aç  ↗" : "View on GitHub  ↗";
        _page = "https://github.com/abivibe/IDMLite/releases";
        Closed += (_, _) => { _lifetime.Cancel(); _lifetime.Dispose(); };
        if (cached != null) Render(cached);
        else
        {
            AddLine(_tr ? "Sürüm notları yükleniyor…" : "Loading release notes…");
            ContentRendered += async (_, _) =>
            {
                var token = _lifetime.Token;
                try
                {
                    var notes = await GitHubUpdateService.GetInstalledNotesAsync(version, token);
                    if (token.IsCancellationRequested) return;
                    if (notes != null) { Render(notes); return; }
                }
                catch (Exception) when (token.IsCancellationRequested) { return; }
                catch (Exception ex) { AppLogger.Warn("UPDATER", $"Release notes unavailable ({ex.GetType().Name})"); }
                if (token.IsCancellationRequested) return;
                Notes.Children.Clear();
                AddLine(_tr ? "Bu sürümün notlarına şu anda ulaşılamıyor. GitHub’dan kontrol edebilirsin."
                            : "Release notes are unavailable right now. You can check GitHub for this release.");
            };
        }
    }

    private void Render(ReleaseSummary release)
    {
        _page = release.Page;
        if (!string.IsNullOrWhiteSpace(release.Title) && release.Title != release.Tag && release.Title != $"IDMLite {release.Tag}")
            Heading.Text = release.Title;
        Notes.Children.Clear();
        var lines = release.Body.Replace("\r", "").Split('\n');
        int tr = Array.FindIndex(lines, line => line.Trim() == "## Türkçe");
        int en = Array.FindIndex(lines, line => line.Trim() == "## English");
        if (tr >= 0 && en >= 0)
        {
            int start = _tr ? tr : en;
            int other = _tr ? en : tr;
            lines = lines[(start + 1)..(other > start ? other : lines.Length)];
        }
        bool code = false;
        foreach (var raw in lines.Take(500))
        {
            var line = raw.Trim();
            if (line.StartsWith("```")) { code = !code; continue; }
            if (line.Length == 0 || line == "---") continue;
            var heading = !code && Regex.IsMatch(line, @"^#{1,6}\s");
            if (heading) line = line.TrimStart('#').TrimStart();
            if (heading && line == release.Title) continue;
            if (!code) line = Regex.Replace(line, @"^[-*+]\s+", "•  ");
            AddLine(code ? raw : line, heading, code);
        }
        if (Notes.Children.Count == 0)
            AddLine(_tr ? "Bu sürüm için açıklama eklenmemiş." : "No notes were published for this release.");
        ReceivedNotes = true;
    }

    private void AddLine(string text, bool heading = false, bool code = false)
    {
        bool bullet = !code && text.StartsWith("•  ");
        if (bullet) text = text[3..];
        var block = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, FontSize = heading ? 16 : 13.5,
            FontWeight = heading ? FontWeights.SemiBold : FontWeights.Normal,
            LineHeight = heading ? 24 : 21, Margin = new Thickness(0, heading ? 14 : 7, 0, 0)
        };
        block.SetResourceReference(TextBlock.ForegroundProperty, heading ? "TextBrush" : "TextSecondaryBrush");
        if (code) { block.FontFamily = new System.Windows.Media.FontFamily("Consolas"); block.Text = text; }
        else
        {
            // GitHub Markdown is untrusted. Only construct text runs, never parse HTML or XAML.
            foreach (var fragment in Regex.Split(text, @"(\*\*[^*]+\*\*|`[^`]+`)", RegexOptions.NonBacktracking))
            {
                if (fragment.Length == 0) continue;
                if (fragment.Length > 4 && fragment.StartsWith("**") && fragment.EndsWith("**"))
                {
                    var label = new Bold(new Run(fragment[2..^2]));
                    label.SetResourceReference(Bold.ForegroundProperty, "TextBrush");
                    block.Inlines.Add(label);
                }
                else if (fragment.Length > 2 && fragment.StartsWith('`') && fragment.EndsWith('`'))
                {
                    var run = new Run(fragment[1..^1]) { FontFamily = new System.Windows.Media.FontFamily("Consolas") };
                    run.SetResourceReference(Run.ForegroundProperty, "AccentBrush");
                    block.Inlines.Add(run);
                }
                else block.Inlines.Add(new Run(fragment));
            }
        }
        if (!bullet) { Notes.Children.Add(block); return; }
        var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
        var dot = new TextBlock { Text = "•", Width = 18, FontSize = 17, Margin = new Thickness(0, 5, 0, 0) };
        dot.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        row.Children.Add(dot);
        row.Children.Add(block);
        Notes.Children.Add(row);
    }

    private void OpenRelease(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(_page) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception) { AddLine(_page); }
    }

    private void Dismiss(object sender, RoutedEventArgs e) => Close();
}
