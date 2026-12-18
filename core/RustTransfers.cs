using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace IDMLite.Core;

internal static partial class RustEngine
{
    internal enum Action { Unsupported, Download, Preview, CheckStatus }
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory), DllImport(Lib)]
    internal static extern Action native_action([In] byte[] data, int length);
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory), DllImport(Lib)]
    internal static extern int player_kind([MarshalAs(UnmanagedType.LPUTF8Str)] string text);
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory), DllImport(Lib)]
    private static extern IntPtr yt_failure([MarshalAs(UnmanagedType.LPUTF8Str)] string text);
    internal static string ClassifyFailure(string message) => Take(yt_failure(message));

    [StructLayout(LayoutKind.Sequential)]
    internal struct VideoProgress
    {
        public int Kind, Eta;
        public long Total, Speed;
        public double Percent;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory), DllImport(Lib)]
    internal static extern VideoProgress yt_progress([MarshalAs(UnmanagedType.LPUTF8Str)] string text);
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory), DllImport(Lib)]
    private static extern IntPtr resolve_link([MarshalAs(UnmanagedType.LPUTF8Str)] string text, int html);
    internal static string? ResolveLink(string text, bool html)
    {
        if (text.Contains('\0')) return null;
        string result = Take(resolve_link(text, html ? 1 : 0));
        return result.Length == 0 ? null : result;
    }

    internal sealed class TorrentMonitor : SafeHandleZeroOrMinusOneIsInvalid
    {
        public TorrentMonitor() : base(true) { SetHandle(torrent_new()); }
        protected override bool ReleaseHandle() { torrent_drop(handle); return true; }
        public void Reset(long bytes, bool restart = false) => torrent_sample(this, bytes, restart ? 2 : 1);
        public double Sample(long bytes) => torrent_sample(this, bytes, 0);
        public bool TryRestart() => torrent_sample(this, 0, 3) != 0;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory), DllImport(Lib)]
    private static extern IntPtr torrent_new();
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory), DllImport(Lib)]
    private static extern void torrent_drop(IntPtr monitor);
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory), DllImport(Lib)]
    private static extern double torrent_sample(TorrentMonitor monitor, long bytes, int mode);
}
