using System.Diagnostics;
using System.IO;
using System.Text;

namespace IDMLite.SetupLauncher;

public sealed record DetectedBrowser(
    string Name,
    string ExecutablePath,
    string ExtensionsPage,
    string NativeHostRegKey,
    bool IsFirefoxFamily = false);

public static class BrowserDetector
{
    private sealed record BrowserDef(
        string Name,
        string[] RelativeExePaths,
        string ExtensionsPage,
        string NativeHostRegKey,
        bool IsFirefoxFamily = false);

    private static readonly BrowserDef[] SupportedBrowsers =
    [
        new("Brave",
            [@"BraveSoftware\Brave-Browser\Application\brave.exe"],
            "brave://extensions",
            @"Software\BraveSoftware\Brave\NativeMessagingHosts\com.idmlite.nativehost"),
        new("Chrome",
            [@"Google\Chrome\Application\chrome.exe"],
            "chrome://extensions",
            @"Software\Google\Chrome\NativeMessagingHosts\com.idmlite.nativehost"),
        new("Opera",
            [@"Programs\Opera\opera.exe", @"Opera\opera.exe", @"Programs\Opera\launcher.exe", @"Opera\launcher.exe"],
            "opera://extensions",
            @"Software\Opera Software\NativeMessagingHosts\com.idmlite.nativehost"),
        new("Opera GX",
            [@"Programs\Opera GX\opera.exe", @"Opera GX\opera.exe", @"Programs\Opera GX\launcher.exe", @"Opera GX\launcher.exe"],
            "opera://extensions",
            @"Software\Opera Software\NativeMessagingHosts\com.idmlite.nativehost"),
        new("Edge",
            [@"Microsoft\Edge\Application\msedge.exe"],
            "edge://extensions",
            @"Software\Microsoft\Edge\NativeMessagingHosts\com.idmlite.nativehost"),
        new("Yandex",
            [@"Yandex\YandexBrowser\Application\browser.exe"],
            "browser://extensions",
            @"Software\Yandex\YandexBrowser\NativeMessagingHosts\com.idmlite.nativehost"),
        new("Floorp",
            [@"Ablaze Floorp\floorp.exe", @"Floorp\floorp.exe"],
            "about:debugging#/runtime/this-firefox",
            @"Software\Mozilla\NativeMessagingHosts\com.idmlite.nativehost",
            IsFirefoxFamily: true)
    ];

    public static List<DetectedBrowser> DetectInstalledBrowsers()
    {
        string[] roots =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
        ];

        var found = new List<DetectedBrowser>();
        foreach (var def in SupportedBrowsers)
        {
            string? exe = roots
                .Where(r => !string.IsNullOrWhiteSpace(r))
                .SelectMany(r => def.RelativeExePaths.Select(rel => Path.Combine(r, rel)))
                .FirstOrDefault(File.Exists);

            if (!string.IsNullOrWhiteSpace(exe))
            {
                found.Add(new DetectedBrowser(def.Name, exe, def.ExtensionsPage, def.NativeHostRegKey, def.IsFirefoxFamily));
            }
        }
        return found;
    }

    /// <summary>
    /// Runs a visible elevated CMD window (inherits SetupLauncher's admin token) that registers
    /// Native Messaging Host keys for all detected browsers, copies the unpacked extension folder path
    /// to clipboard, opens the extension pages for one-click unpacked loading, and closes automatically.
    /// Does not tamper with Chromium's cryptographically signed Secure Preferences.
    /// </summary>
    public static async Task RunExtensionSetupCmdAsync(string installDir, List<DetectedBrowser> browsers)
    {
        if (browsers.Count == 0) return;

        string chromeManifest = Path.Combine(installDir, "extension", "native_host", "com.idmlite.nativehost.json");
        string firefoxManifest = Path.Combine(installDir, "extension", "native_host", "com.idmlite.nativehost.firefox.json");
        string unpackedDir = Path.Combine(installDir, "extension");

        string scriptPath = Path.Combine(Path.GetTempPath(), $"idmlite_ext_setup_{Guid.NewGuid():N}.cmd");
        var sb = new StringBuilder();
        sb.AppendLine("@echo off");
        sb.AppendLine("chcp 65001 >nul");
        sb.AppendLine("title IDMLite - Browser Extension Setup");
        sb.AppendLine("echo =====================================================");
        sb.AppendLine("echo   IDMLite v1.0.4 - Browser Extension Integration");
        sb.AppendLine("echo =====================================================");
        sb.AppendLine("echo.");

        var registeredKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var b in browsers)
        {
            string manifest = b.IsFirefoxFamily ? firefoxManifest : chromeManifest;
            sb.AppendLine($"echo [+] Detected browser: {b.Name}");
            if (registeredKeys.Add(b.NativeHostRegKey))
            {
                sb.AppendLine($"reg add \"HKLM\\{b.NativeHostRegKey}\" /ve /t REG_SZ /d \"{manifest}\" /f >nul 2>&1");
                sb.AppendLine($"reg add \"HKCU\\{b.NativeHostRegKey}\" /ve /t REG_SZ /d \"{manifest}\" /f >nul 2>&1");
            }
        }

        // Also ensure Chrome key is registered for Opera / Opera GX compatibility
        if (browsers.Any(b => b.Name is "Opera" or "Opera GX"))
        {
            sb.AppendLine($"reg add \"HKLM\\Software\\Google\\Chrome\\NativeMessagingHosts\\com.idmlite.nativehost\" /ve /t REG_SZ /d \"{chromeManifest}\" /f >nul 2>&1");
            sb.AppendLine($"reg add \"HKCU\\Software\\Google\\Chrome\\NativeMessagingHosts\\com.idmlite.nativehost\" /ve /t REG_SZ /d \"{chromeManifest}\" /f >nul 2>&1");
        }

        sb.AppendLine("echo.");
        sb.AppendLine($"echo [+] Native Messaging Host registered for all detected browsers.");
        sb.AppendLine($"echo|set /p=\"{unpackedDir}\"|clip");
        sb.AppendLine($"echo [+] Unpacked extension folder copied to clipboard: {unpackedDir}");
        sb.AppendLine("echo.");

        foreach (var b in browsers)
        {
            sb.AppendLine($"echo [*] Opening extensions page in {b.Name}...");
            sb.AppendLine($"start \"\" \"{b.ExecutablePath}\" \"{b.ExtensionsPage}\"");
        }

        sb.AppendLine("timeout /t 2 /nobreak >nul");
        sb.AppendLine("exit /b 0");

        await File.WriteAllTextAsync(scriptPath, sb.ToString(), new UTF8Encoding(false)).ConfigureAwait(false);
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c \"\"{scriptPath}\"\"",
                UseShellExecute = false,
                CreateNoWindow = false
            };
            using var proc = Process.Start(psi);
            if (proc != null)
            {
                await proc.WaitForExitAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            try { File.Delete(scriptPath); } catch { }
        }
    }
}
