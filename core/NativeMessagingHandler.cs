using System.Diagnostics;
using System.IO.Pipes;
using System.Text.Json;

namespace IDMLite.Core;

public static class NativeMessagingHandler
{
    public static async Task RunAsync()
    {
        using Stream stdin = Console.OpenStandardInput();
        using Stream stdout = Console.OpenStandardOutput();
        try
        {
            while (true)
            {
                byte[] json = await NativePipe.ReadBytesAsync(stdin, CancellationToken.None).ConfigureAwait(false);
                byte[] response = await ProcessNativeMessageAsync(json).ConfigureAwait(false);
                await NativePipe.WriteBytesAsync(stdout, response, CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (IOException) { }
    }

    private static async Task<byte[]> ProcessNativeMessageAsync(byte[] json)
    {
        byte[] offline = """{"success":false,"online":false,"error":"IDMLite native bridge is unavailable."}"""u8.ToArray();
        try
        {
            var action = RustEngine.native_action(json, json.Length);
            if (action == RustEngine.Action.Unsupported)
                return """{"success":false,"error":"Unsupported native action."}"""u8.ToArray();

            string name = NativePipe.Name(new SettingsManager().Current.IpcToken);
            using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, NativePipe.Options);
            try { await pipe.ConnectAsync(500).ConfigureAwait(false); }
            catch (TimeoutException) when (action == RustEngine.Action.Download)
            {
                if (Environment.ProcessPath is not string exe) return offline;
                using var started = Process.Start(new ProcessStartInfo(exe)
                {
                    Arguments = "--minimized", UseShellExecute = false, CreateNoWindow = true
                });
                await pipe.ConnectAsync(3000).ConfigureAwait(false);
            }

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(action == RustEngine.Action.Preview ? 49 : 8));
            await NativePipe.WriteBytesAsync(pipe, json, timeout.Token).ConfigureAwait(false);
            return await NativePipe.ReadBytesAsync(pipe, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or TimeoutException or
            OperationCanceledException or JsonException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return offline;
        }
    }
}
