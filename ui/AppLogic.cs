using System.Runtime.InteropServices;
using IDMLite.Core;
using IDMLite.Models;

namespace IDMLite;
internal static class AppLogic
{
    private const string Library = "idmlite_app.dll";

    [StructLayout(LayoutKind.Sequential)]
    internal readonly struct Row(DownloadItemViewModel vm)
    {
        public readonly DownloadStatus Status = vm.Status;
        public readonly int Torrent = vm.IsSingleFile ? 0 : 1;
        public readonly int Sized = vm.TotalSize > 0 ? 1 : 0;
        public readonly DownloadCategory Category = vm.Category;
        public readonly double Progress = vm.ProgressPercentage;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Dashboard
    {
        public int Active, Unfinished, Completed, Torrents, Total, State;
        public double Progress;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory), DllImport(Library)] internal static extern int can_submit(int torrent, int named, int sized, int probed);
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory), DllImport(Library)] internal static extern int byte_unit(long bytes);
    [Flags] internal enum Display { Complete = 1, Speed = 2, Remaining = 4 }
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory), DllImport(Library)] internal static extern Display row_flags(DownloadStatus status, double progress);
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory), DllImport(Library)] internal static extern Dashboard dashboard([In] Row[] rows, int count);
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory), DllImport(Library)] private static extern int visible(Row row, int filter, int textMatch);
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory), DllImport(Library)] internal static extern int selection(int checkedCount, int selectedCount);
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory), DllImport(Library)] internal static extern int setting(int kind, int value);
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory), DllImport(Library)] internal static extern long speed_limit(double value, int unit);

    internal static IEnumerable<DownloadItemViewModel> Filter(IEnumerable<DownloadItemViewModel> rows, string tag, string search)
    {
        int filter = tag switch
        {
            "Torrent" => -3, "Unfinished" => -2, "Finished" => -1,
            _ => Enum.TryParse<DownloadCategory>(tag, out var category) ? (int)category : 0
        };
        bool empty = string.IsNullOrWhiteSpace(search);
        foreach (var row in rows)
        {
            // Keep .NET ordinal Unicode comparison for Turkish filenames and URLs.
            bool match = empty || row.FileName.Contains(search, StringComparison.OrdinalIgnoreCase)
                || row.Url.Contains(search, StringComparison.OrdinalIgnoreCase);
            if (visible(new Row(row), filter, match ? 1 : 0) != 0) yield return row;
        }
    }
}
