using System.Diagnostics;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace IDMLite.Core.Services;

public sealed class GitHubReleaseUpdateInfo
{
    public Version CurrentVersion { get; init; } = new(1, 0, 4, 3);
    public Version LatestVersion { get; init; } = new(1, 0, 4, 3);
    public string TagName { get; init; } = string.Empty;
    public string ReleaseName { get; init; } = string.Empty;
    public string ReleaseNotes { get; init; } = string.Empty;
    public string ReleaseUrl { get; init; } = string.Empty;
    public string InstallerUrl { get; init; } = string.Empty;
    public string InstallerFileName { get; init; } = string.Empty;
    public long InstallerSizeBytes { get; init; }
    public string? Sha256AssetUrl { get; init; }
}

public static class GitHubUpdateService
{
    public const string LatestReleaseApiUrl = "https://api.github.com/repos/abivibe/IDMLite/releases/latest";

    private static readonly HttpClient Http = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = true })
        {
            Timeout = TimeSpan.FromSeconds(15)
        };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("IDMLite", "1.0.4.3"));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    public static Version GetCurrentAppVersion(Assembly? entryAssembly = null)
    {
        try
        {
            var asm = entryAssembly ?? Assembly.GetEntryAssembly() ?? typeof(GitHubUpdateService).Assembly;
            var infoAttr = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (TryParseVersion(infoAttr, out var parsedInfo)) return parsedInfo;

            var asmVer = asm.GetName().Version;
            if (asmVer != null)
            {
                return asmVer;
            }
        }
        catch { }
        return new Version(1, 0, 4, 3);
    }

    public static bool TryParseVersion(string? raw, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(raw)) return false;

        var m = Regex.Match(raw.Trim(), @"(\d+)\.(\d+)(?:\.(\d+))?(?:\.(\d+))?");
        if (!m.Success) return false;

        int major = int.Parse(m.Groups[1].Value);
        int minor = int.Parse(m.Groups[2].Value);
        int build = m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0;
        if (m.Groups[4].Success)
        {
            int rev = int.Parse(m.Groups[4].Value);
            version = new Version(major, minor, build, rev);
        }
        else
        {
            version = new Version(major, minor, build);
        }
        return true;
    }

    public static bool IsNewerVersion(Version latest, Version current)
    {
        var normLatest = new Version(latest.Major, latest.Minor, Math.Max(0, latest.Build), Math.Max(0, latest.Revision));
        var normCurrent = new Version(current.Major, current.Minor, Math.Max(0, current.Build), Math.Max(0, current.Revision));
        return normLatest > normCurrent;
    }

    public static async Task<GitHubReleaseUpdateInfo?> CheckForUpdateAsync(Version? currentVersion = null, CancellationToken ct = default)
    {
        var current = currentVersion ?? GetCurrentAppVersion();
        try
        {
            using var resp = await Http.GetAsync(LatestReleaseApiUrl, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;

            await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
            var root = doc.RootElement;

            if (root.TryGetProperty("draft", out var draftProp) && draftProp.ValueKind == JsonValueKind.True)
                return null;
            if (root.TryGetProperty("prerelease", out var preProp) && preProp.ValueKind == JsonValueKind.True)
                return null;

            string tagName = root.TryGetProperty("tag_name", out var tagProp) ? tagProp.GetString() ?? "" : "";
            string releaseName = root.TryGetProperty("name", out var nameProp) ? nameProp.GetString() ?? tagName : tagName;
            string releaseBody = root.TryGetProperty("body", out var bodyProp) ? bodyProp.GetString() ?? "" : "";
            string htmlUrl = root.TryGetProperty("html_url", out var urlProp) ? urlProp.GetString() ?? "" : "";

            if (!TryParseVersion(tagName, out var latestVersion) && !TryParseVersion(releaseName, out latestVersion))
                return null;

            if (!IsNewerVersion(latestVersion, current))
                return null;

            string? installerUrl = null;
            string? installerFileName = null;
            long installerSize = 0;
            string? sha256AssetUrl = null;

            if (root.TryGetProperty("assets", out var assetsProp) && assetsProp.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assetsProp.EnumerateArray())
                {
                    string assetName = asset.TryGetProperty("name", out var an) ? an.GetString() ?? "" : "";
                    string dlUrl = asset.TryGetProperty("browser_download_url", out var au) ? au.GetString() ?? "" : "";
                    long size = asset.TryGetProperty("size", out var sz) && sz.TryGetInt64(out long s) ? s : 0;

                    if (!IsTrustedGitHubUrl(dlUrl)) continue;

                    if (assetName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                        assetName.Contains("IDMLite_Setup", StringComparison.OrdinalIgnoreCase) &&
                        !assetName.StartsWith("Test_", StringComparison.OrdinalIgnoreCase))
                    {
                        installerUrl = dlUrl;
                        installerFileName = assetName;
                        installerSize = size;
                    }
                    else if (assetName.EndsWith(".exe.sha256", StringComparison.OrdinalIgnoreCase) &&
                             assetName.Contains("IDMLite_Setup", StringComparison.OrdinalIgnoreCase) &&
                             !assetName.StartsWith("Test_", StringComparison.OrdinalIgnoreCase))
                    {
                        sha256AssetUrl = dlUrl;
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(installerUrl) || string.IsNullOrWhiteSpace(installerFileName))
                return null;

            return new GitHubReleaseUpdateInfo
            {
                CurrentVersion = current,
                LatestVersion = latestVersion,
                TagName = tagName,
                ReleaseName = releaseName,
                ReleaseNotes = releaseBody,
                ReleaseUrl = htmlUrl,
                InstallerUrl = installerUrl,
                InstallerFileName = installerFileName,
                InstallerSizeBytes = installerSize,
                Sha256AssetUrl = sha256AssetUrl
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch
        {
            return null;
        }
    }

    public static async Task<ReleaseSummary?> GetInstalledNotesAsync(Version installed, CancellationToken ct)
    {
        foreach (string tag in new[] { $"v{installed}", installed.ToString() })
        {
            var url = $"https://api.github.com/repos/abivibe/IDMLite/releases/tags/{tag}";
            using var response = await Http.GetAsync(url, ct).ConfigureAwait(false);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound) continue;
            response.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            var root = doc.RootElement;
            if (root.GetProperty("tag_name").GetString() != tag) continue;
            return new ReleaseSummary(tag, root.GetProperty("name").GetString() ?? tag,
                root.GetProperty("body").GetString() ?? "");
        }
        return null;
    }

    public static bool IsTrustedGitHubUrl(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        if (!uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)) return false;
        string host = uri.Host.ToLowerInvariant();
        return host == "github.com" ||
               host.EndsWith(".github.com") ||
               host == "githubusercontent.com" ||
               host.EndsWith(".githubusercontent.com");
    }

    public static async Task<string?> FetchExpectedSha256Async(string? sha256AssetUrl, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(sha256AssetUrl) || !IsTrustedGitHubUrl(sha256AssetUrl))
            return null;
        try
        {
            string text = await Http.GetStringAsync(sha256AssetUrl, ct).ConfigureAwait(false);
            var match = Regex.Match(text, @"\b([A-Fa-f0-9]{64})\b");
            return match.Success ? match.Groups[1].Value.ToUpperInvariant() : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Copies Updater.exe and required runtime files to a temporary directory outside the install folder
    /// so Inno Setup can cleanly overwrite every file in the installation directory without file locks.
    /// </summary>
    public static bool LaunchStagedUpdater(string sourceAppDir, GitHubReleaseUpdateInfo update, int parentPid)
    {
        string sourceUpdater = Path.Combine(sourceAppDir, "Updater.exe");
        if (!File.Exists(sourceUpdater))
        {
            // Dev fallback: check sibling updater build output
            string devCandidate = Path.GetFullPath(Path.Combine(sourceAppDir, @"..\..\..\..\updater\bin\Release\net9.0-windows\Updater.exe"));
            if (!File.Exists(devCandidate))
                devCandidate = Path.GetFullPath(Path.Combine(sourceAppDir, @"..\..\..\..\updater\bin\Debug\net9.0-windows\Updater.exe"));
            if (File.Exists(devCandidate))
            {
                sourceAppDir = Path.GetDirectoryName(devCandidate)!;
                sourceUpdater = devCandidate;
            }
            else
            {
                return false;
            }
        }

        string stageDir = Path.Combine(Path.GetTempPath(), "IDMLite_Updater_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(stageDir);

        var skipFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "ffmpeg.exe", "ffprobe.exe", "node.exe", "yt-dlp.exe", "idm_social_engine.exe",
            "IDMLite.exe", "IDMLite.dll", "IDMLite.deps.json", "IDMLite.runtimeconfig.json",
            "IDMLite.crx", "SHA256SUMS.json"
        };

        foreach (string file in Directory.GetFiles(sourceAppDir))
        {
            string fileName = Path.GetFileName(file);
            if (skipFiles.Contains(fileName)) continue;
            string ext = Path.GetExtension(fileName);
            if (ext.Equals(".exe", StringComparison.OrdinalIgnoreCase) && !fileName.Equals("Updater.exe", StringComparison.OrdinalIgnoreCase))
                continue;
            try
            {
                File.Copy(file, Path.Combine(stageDir, fileName), overwrite: true);
            }
            catch { }
        }

        string stagedExe = Path.Combine(stageDir, "Updater.exe");
        if (!File.Exists(stagedExe)) return false;

        string installDir = AppContext.BaseDirectory.TrimEnd('\\', '/');
        var psi = new ProcessStartInfo
        {
            FileName = stagedExe,
            WorkingDirectory = stageDir,
            UseShellExecute = false
        };
        psi.ArgumentList.Add("--install-dir");
        psi.ArgumentList.Add(installDir);
        psi.ArgumentList.Add("--download-url");
        psi.ArgumentList.Add(update.InstallerUrl);
        psi.ArgumentList.Add("--version");
        psi.ArgumentList.Add(update.LatestVersion.ToString());
        psi.ArgumentList.Add("--current-version");
        psi.ArgumentList.Add(update.CurrentVersion.ToString());
        psi.ArgumentList.Add("--parent-pid");
        psi.ArgumentList.Add(parentPid.ToString());
        if (!string.IsNullOrWhiteSpace(update.Sha256AssetUrl))
        {
            psi.ArgumentList.Add("--sha256-url");
            psi.ArgumentList.Add(update.Sha256AssetUrl);
        }

        Process.Start(psi);
        return true;
    }
}
