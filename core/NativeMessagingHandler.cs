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

            bool launched = false;
            var clock = Stopwatch.StartNew();
            int budget = action == RustEngine.Action.Download ? 4000 : 1100;
            using var pipe = await ConnectAsync().ConfigureAwait(false);
            if (pipe == null) return offline;

            async Task<NamedPipeClientStream?> ConnectAsync()
            {
                while (clock.ElapsedMilliseconds < budget)
                {
                    if (SettingsManager.ReadBridgeToken() is string token)
                    {
                        var client = new NamedPipeClientStream(".", NativePipe.Name(token), PipeDirection.InOut, NativePipe.Options);
                        try
                        {
                            await client.ConnectAsync(350).ConfigureAwait(false);
                            return client;
                        }
                        catch (TimeoutException) { client.Dispose(); }
                        catch { client.Dispose(); throw; }
                    }
                    if (!launched && action == RustEngine.Action.Download && Environment.ProcessPath is string exe)
                    {
                        using var started = Process.Start(new ProcessStartInfo(exe)
                        {
                            Arguments = "--minimized", UseShellExecute = false, CreateNoWindow = true
                        });
                        launched = true;
                    }
                    await Task.Delay(100).ConfigureAwait(false);
                }
                return null;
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
