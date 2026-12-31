using System.Text.Json;

namespace IDMLite.Core.Services;

public sealed record ReleaseSummary(string Tag, string Title, string Body)
{
    public string Page => "https://github.com/abivibe/IDMLite/releases/tag/" + Uri.EscapeDataString(Tag);
}

public sealed class UpgradeNotice(string installDirectory, string dataDirectory, Version current)
{
    private string Cache => Path.Combine(dataDirectory, "pending-release.json");
    private string Seen => Path.Combine(dataDirectory, "release-seen.txt");

    public bool Pending()
    {
        try
        {
            var marker = Path.Combine(installDirectory, "upgrade-version.txt");
            if (!File.Exists(marker) || new FileInfo(marker).Length > 128) return false;
            var parts = File.ReadAllText(marker).Trim().Split(' ');
            return parts.Length == 2 && Version.TryParse(parts[0], out var previous)
                && parts[1] == current.ToString() && GitHubUpdateService.IsNewerVersion(current, previous)
                && (!File.Exists(Seen) || File.ReadAllText(Seen) != parts[1]);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    public void Remember(GitHubReleaseUpdateInfo update)
    {
        try
        {
            var notes = new ReleaseSummary(update.TagName, update.ReleaseName, update.ReleaseNotes);
            File.WriteAllText(Cache, JsonSerializer.Serialize(notes));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public ReleaseSummary? Cached()
    {
        try
        {
            if (!File.Exists(Cache) || new FileInfo(Cache).Length > 512000) return null;
            var notes = JsonSerializer.Deserialize<ReleaseSummary>(File.ReadAllText(Cache));
            return notes is { Tag: not null, Body: not null, Title: not null }
                && Version.TryParse(notes.Tag.TrimStart('v', 'V'), out var version) && current == version ? notes : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    public void Acknowledge()
    {
        try
        {
            File.WriteAllText(Seen, current.ToString());
            File.Delete(Cache);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
