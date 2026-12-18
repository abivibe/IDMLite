using System.Runtime.InteropServices;
using System.Text.Json;
using Utf8 = System.Runtime.InteropServices.UnmanagedType;

namespace IDMLite.Core;

internal static partial class RustEngine
{
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory), DllImport(Lib)] internal static extern int media_kind([MarshalAs(Utf8.LPUTF8Str)] string url);
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory), DllImport(Lib)] internal static extern int recover_page([MarshalAs(Utf8.LPUTF8Str)] string url, [MarshalAs(Utf8.LPUTF8Str)] string referer);
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory), DllImport(Lib)] internal static extern int video([MarshalAs(Utf8.LPUTF8Str)] string url, [MarshalAs(Utf8.LPUTF8Str)] string ext);
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory), DllImport(Lib)] private static extern IntPtr hls_parse([MarshalAs(Utf8.LPUTF8Str)] string text, int master);
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory), DllImport(Lib)] private static extern IntPtr segment_plan(long size, int connections);
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory), DllImport(Lib)] internal static extern double reserve_tokens(double balance, double seconds, long limit, int count);

    internal static List<string> Playlist(string text, string url, bool master)
    {
        if (text.Contains('\0')) throw new InvalidDataException("Invalid HLS manifest.");
        var entries = JsonSerializer.Deserialize<string[]>(Take(hls_parse(text, master ? 1 : 0)))!;
        var baseUri = new Uri(url);
        return entries.Select(entry => new Uri(baseUri, entry).ToString()).ToList();
    }

    internal static List<DownloadSegment> Plan(long size, int connections)
    {
        var ends = JsonSerializer.Deserialize<long[]>(Take(segment_plan(size, connections)))!;
        return ends.Select((end, i) => new DownloadSegment(i, i == 0 ? 0 : ends[i - 1] + 1, end)).ToList();
    }
}
