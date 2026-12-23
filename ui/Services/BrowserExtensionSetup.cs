using System.Text.Json;

namespace IDMLite.Services;

internal static class BrowserExtensionSetup
{
    private const string ChromiumId = "gdcnkipjepgidojhonbcfpgagchjcdci";
    private const string FirefoxId = "idmlite@extension";

    internal static string CreatePolicy(string browser, string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
            uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 || address.Contains(';'))
            throw new ArgumentException("Use a valid HTTPS distribution URL.");
        object policy = browser switch
        {
            "Firefox" => new { policies = new { ExtensionSettings = new Dictionary<string, object> {
                [FirefoxId] = new { installation_mode = "force_installed", install_url = uri.AbsoluteUri }
            } } },
            "Brave" or "Chrome" or "Yandex" or "Edge" => new { ExtensionInstallForcelist = new[] { $"{ChromiumId};{uri.AbsoluteUri}" } },
            _ => throw new NotSupportedException("This browser has no supported FORCE policy in IDMLite.")
        };
        return JsonSerializer.Serialize(policy, new JsonSerializerOptions { WriteIndented = true });
    }
}
