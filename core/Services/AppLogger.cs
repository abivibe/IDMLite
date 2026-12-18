using System.Text;
using System.Text.RegularExpressions;

namespace IDMLite.Core.Services;

/// <summary>
/// Thread-safe persistent application activity logger.
/// Writes human-readable timestamped entries to IDMLite_Log.txt in the installation directory
/// (falling back to %LocalAppData%\IDMLite\IDMLite_Log.txt if the install folder is read-only).
/// </summary>
public static class AppLogger
{
    private const long MaxLogBytes = 10 * 1024 * 1024; // 10 MB
    private static readonly object Gate = new();
    private static string? _resolvedLogPath;
    private static readonly Regex SecretParamRegex = new(
        @"([?&](?:token|access_token|auth|key|api_key|apikey|sig|signature|pass|password|cookie|session|phpsessid)=)([^&\s""']+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static string LogFilePath
    {
        get
        {
            lock (Gate)
            {
                return _resolvedLogPath ??= ResolveWritableLogPath();
            }
        }
    }

    public static void Info(string category, string message) => Write("INFO ", category, message, null);
    public static void Warn(string category, string message) => Write("WARN ", category, message, null);
    public static void Error(string category, string message, Exception? ex = null) => Write("ERROR", category, message, ex);

    public static string SanitizeUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return "";
        return SecretParamRegex.Replace(url, "$1[REDACTED]");
    }

    private static string SanitizeText(string text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        string cleaned = SecretParamRegex.Replace(text, "$1[REDACTED]");
        cleaned = cleaned.Replace('\r', ' ').Replace('\n', ' ');
        return cleaned.Length > 2000 ? cleaned[..2000] + "..." : cleaned;
    }

    private static void Write(string level, string category, string message, Exception? ex)
    {
        try
        {
            string timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff");
            string safeCat = string.IsNullOrWhiteSpace(category) ? "APP" : category.Trim().ToUpperInvariant();
            var sb = new StringBuilder();
            sb.Append('[').Append(timestamp).Append("] [").Append(level).Append("] [").Append(safeCat).Append("] ")
              .Append(SanitizeText(message));
            if (ex != null)
            {
                sb.Append(" | Exception=").Append(ex.GetType().Name).Append(": ").Append(SanitizeText(ex.Message));
                if (ex.InnerException != null)
                {
                    sb.Append(" -> ").Append(ex.InnerException.GetType().Name).Append(": ").Append(SanitizeText(ex.InnerException.Message));
                }
            }
            sb.AppendLine();
            string line = sb.ToString();

            lock (Gate)
            {
                string path = _resolvedLogPath ??= ResolveWritableLogPath();
                RotateIfOversized(path);
                File.AppendAllText(path, line, new UTF8Encoding(false));
            }
        }
        catch
        {
            // Logging must never crash or block application operations
        }
    }

    private static string ResolveWritableLogPath()
    {
        string? testDataDir = Environment.GetEnvironmentVariable("IDMLITE_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(testDataDir))
        {
            try
            {
                Directory.CreateDirectory(testDataDir);
                return Path.Combine(testDataDir, "IDMLite_Log.txt");
            }
            catch { }
        }

        // Primary: installation directory (<AppContext.BaseDirectory>\IDMLite_Log.txt)
        string installLog = Path.Combine(AppContext.BaseDirectory, "IDMLite_Log.txt");
        if (CanWriteToFile(installLog))
        {
            return installLog;
        }

        // Fallback: %LocalAppData%\IDMLite\IDMLite_Log.txt
        string fallbackDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "IDMLite");
        try { Directory.CreateDirectory(fallbackDir); } catch { }
        return Path.Combine(fallbackDir, "IDMLite_Log.txt");
    }

    private static bool CanWriteToFile(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void RotateIfOversized(string path)
    {
        try
        {
            if (!File.Exists(path)) return;
            var fi = new FileInfo(path);
            if (fi.Length < MaxLogBytes) return;

            // Keep the newest ~2 MB so log stays readable even if folder does not allow creating new files
            const int keepBytes = 2 * 1024 * 1024;
            byte[] tail;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                long start = Math.Max(0, fs.Length - keepBytes);
                fs.Seek(start, SeekOrigin.Begin);
                tail = new byte[fs.Length - start];
                int offset = 0;
                while (offset < tail.Length)
                {
                    int read = fs.Read(tail, offset, tail.Length - offset);
                    if (read <= 0) break;
                    offset += read;
                }
            }
            using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read))
            {
                fs.Write(tail, 0, tail.Length);
            }
        }
        catch { }
    }
}
