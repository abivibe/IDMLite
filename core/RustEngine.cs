using System.Net;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace IDMLite.Core;

internal static partial class RustEngine
{
    private const string Lib = "idmlite_app.dll";
    private sealed class Transfer : SafeHandleZeroOrMinusOneIsInvalid
    {
        public Transfer() : base(true) { }
        protected override bool ReleaseHandle() { http_drop(handle); return true; }
        public void Cancel() => http_cancel(this);
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory), DllImport(Lib)] private static extern Transfer http_new();
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory), DllImport(Lib)] private static extern void http_drop(IntPtr handle);
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory), DllImport(Lib)] private static extern void http_cancel(Transfer transfer);
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory), DllImport(Lib)] private static extern IntPtr http_open(Transfer transfer,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string url, int head,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string headers);
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory), DllImport(Lib)] private static extern int http_read(Transfer transfer, IntPtr buffer, int count);
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory), DllImport(Lib)] private static extern void text_drop(IntPtr text);

    private static string Take(IntPtr text)
    {
        if (text == IntPtr.Zero) throw new HttpRequestException("Rust HTTP transport failed.");
        try { return Marshal.PtrToStringUTF8(text)!; }
        finally { text_drop(text); }
    }

    internal static Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        => Task.Run(() =>
        {
            if (request.Method != HttpMethod.Head && request.Method != HttpMethod.Get)
                throw new NotSupportedException(request.Method.Method);
            var transfer = http_new();
            try
            {
                var headers = request.Headers.NonValidated.Select(h => new[] { h.Key, h.Value.ToString() });
                using var registration = ct.Register(transfer.Cancel);
                var ptr = http_open(transfer, request.RequestUri!.AbsoluteUri,
                    request.Method == HttpMethod.Head ? 1 : 0, JsonSerializer.Serialize(headers));
                if (ptr == IntPtr.Zero) ct.ThrowIfCancellationRequested();
                using var json = JsonDocument.Parse(Take(ptr));
                ct.ThrowIfCancellationRequested();
                var root = json.RootElement;
                var response = new HttpResponseMessage((HttpStatusCode)root.GetProperty("status").GetInt32())
                {
                    RequestMessage = request,
                    Content = new StreamContent(new ResponseStream(transfer))
                };
                foreach (var pair in root.GetProperty("headers").EnumerateArray())
                {
                    string key = pair[0].GetString()!, value = pair[1].GetString()!;
                    if (!response.Headers.TryAddWithoutValidation(key, value))
                        response.Content.Headers.TryAddWithoutValidation(key, value);
                }
                return response;
            }
            catch { transfer.Dispose(); throw; }
        }, ct);

    private sealed class ResponseStream(Transfer transfer) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing) transfer.Dispose();
            base.Dispose(disposing);
        }
        private unsafe int Receive(Memory<byte> buffer, CancellationToken ct)
        {
            using var registration = ct.Register(transfer.Cancel);
            using var pin = buffer.Pin();
            int n = http_read(transfer, (IntPtr)pin.Pointer, buffer.Length);
            ct.ThrowIfCancellationRequested();
            return n < 0 ? throw new IOException("Rust HTTP stream interrupted.") : n;
        }
        public override int Read(byte[] buffer, int offset, int count) => Receive(buffer.AsMemory(offset, count), default);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct)
            => ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
            => new(Task.Run(() => Receive(buffer, ct), ct));
    }
}

