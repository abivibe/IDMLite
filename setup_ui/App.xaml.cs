using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;

namespace IDMLite.SetupLauncher;

public partial class App : Application
{
    public const string PayloadMagic = "IDMLITE_PAYLD_V1";

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Silent / automated passthrough mode (used by Updater.exe and silent deployments):
        // Extract embedded Inno Setup payload and forward all CLI arguments without showing UI.
        bool isSilent = e.Args.Any(a =>
            a.Equals("/VERYSILENT", StringComparison.OrdinalIgnoreCase) ||
            a.Equals("/SILENT", StringComparison.OrdinalIgnoreCase) ||
            a.Equals("--silent", StringComparison.OrdinalIgnoreCase));

        if (isSilent)
        {
            int code = await RunSilentPassthroughAsync(e.Args);
            Shutdown(code);
            return;
        }

        ShutdownMode = ShutdownMode.OnMainWindowClose;
        var win = new MainWindow(e.Args);
        MainWindow = win;
        win.Show();
    }

    public static bool TryLocateEmbeddedPayload(string exePath, out long offset, out long length)
    {
        offset = 0;
        length = 0;
        try
        {
            using var fs = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (fs.Length < 32) return false;
            fs.Seek(-32, SeekOrigin.End);
            using var br = new BinaryReader(fs, Encoding.ASCII, leaveOpen: true);
            long off = br.ReadInt64();
            long len = br.ReadInt64();
            byte[] magicBytes = br.ReadBytes(16);
            string magic = Encoding.ASCII.GetString(magicBytes);
            if (magic != PayloadMagic) return false;
            if (off <= 0 || len <= 0 || off + len > fs.Length - 32) return false;
            offset = off;
            length = len;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static async Task<string> ExtractEmbeddedPayloadAsync(IProgress<double>? progress = null, CancellationToken ct = default)
    {
        string selfPath = Environment.ProcessPath
            ?? Process.GetCurrentProcess().MainModule?.FileName
            ?? throw new InvalidOperationException("Setup executable path could not be resolved.");

        if (!TryLocateEmbeddedPayload(selfPath, out long offset, out long length))
        {
            throw new InvalidOperationException("Embedded installer payload was not found inside this package.");
        }

        string tempDir = Path.Combine(Path.GetTempPath(), $"IDMLite_Setup_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string payloadPath = Path.Combine(tempDir, "IDMLite_Installer_Payload.exe");

        await using var src = new FileStream(selfPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 131072, useAsync: true);
        src.Seek(offset, SeekOrigin.Begin);
        await using var dst = new FileStream(payloadPath, FileMode.Create, FileAccess.Write, FileShare.None, 131072, useAsync: true);

        byte[] buffer = new byte[131072];
        long remaining = length;
        long copied = 0;
        while (remaining > 0)
        {
            ct.ThrowIfCancellationRequested();
            int toRead = (int)Math.Min(buffer.Length, remaining);
            int read = await src.ReadAsync(buffer.AsMemory(0, toRead), ct).ConfigureAwait(false);
            if (read <= 0) throw new EndOfStreamException("Unexpected end of embedded installer payload.");
            await dst.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            remaining -= read;
            copied += read;
            progress?.Report((double)copied / length);
        }

        return payloadPath;
    }

    private static async Task<int> RunSilentPassthroughAsync(string[] args)
    {
        string? payloadPath = null;
        try
        {
            payloadPath = await ExtractEmbeddedPayloadAsync();
            var psi = new ProcessStartInfo
            {
                FileName = payloadPath,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (string arg in args)
            {
                psi.ArgumentList.Add(arg);
            }
            using var proc = Process.Start(psi);
            if (proc == null) return 1;
            await proc.WaitForExitAsync();
            return proc.ExitCode;
        }
        catch
        {
            return 1;
        }
        finally
        {
            CleanupPayload(payloadPath);
        }
    }

    public static void CleanupPayload(string? payloadPath)
    {
        if (string.IsNullOrWhiteSpace(payloadPath)) return;
        try
        {
            string? dir = Path.GetDirectoryName(payloadPath);
            if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
        catch { }
    }
}
