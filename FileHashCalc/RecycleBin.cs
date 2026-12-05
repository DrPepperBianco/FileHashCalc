using System.IO;
using System.Runtime.InteropServices;

namespace FileHashCalc;

/// <summary>Moves files to the Windows recycle bin (like deleting in Explorer).</summary>
public static class RecycleBin
{
    private const uint FO_DELETE = 3;
    private const ushort FOF_SILENT = 0x0004;
    private const ushort FOF_NOCONFIRMATION = 0x0010;
    private const ushort FOF_ALLOWUNDO = 0x0040;
    private const ushort FOF_WANTNUKEWARNING = 0x4000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public nint hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public nint hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperationW(ref SHFILEOPSTRUCT fileOp);

    /// <summary>
    /// Moves the files to the recycle bin. Our own dialog already asked for confirmation; Windows still
    /// warns if a file cannot go to the recycle bin and would be deleted permanently (e.g. network drive)
    /// and reports errors such as files in use.
    /// </summary>
    /// <returns>False if the operation failed or was cancelled (possibly after some files were moved).</returns>
    public static bool MoveToRecycleBin(IEnumerable<string> paths, nint ownerWindow)
    {
        // Full paths are required, otherwise Windows deletes permanently.
        var list = paths.Select(Path.GetFullPath).ToList();
        if (list.Count == 0)
            return true;

        var fileOp = new SHFILEOPSTRUCT
        {
            hwnd = ownerWindow,
            wFunc = FO_DELETE,
            pFrom = string.Join('\0', list) + "\0\0",   // double-null-terminated list
            fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_WANTNUKEWARNING | FOF_SILENT,
        };

        return SHFileOperationW(ref fileOp) == 0 && !fileOp.fAnyOperationsAborted;
    }
}
