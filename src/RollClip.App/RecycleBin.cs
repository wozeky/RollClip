using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace RollClip.App;

/// <summary>
/// Moves managed clip files to the Windows Recycle Bin instead of permanent deletion
/// using SHFileOperationW (FO_DELETE + FOF_ALLOWUNDO), with brief retry backoff if a
/// preview player just released its handle.
/// </summary>
internal static class RecycleBin
{
    private const uint FoDelete = 0x0003;
    private const ushort FofSilent = 0x0004;
    private const ushort FofNoConfirmation = 0x0010;
    private const ushort FofAllowUndo = 0x0040;
    private const ushort FofNoErrorUi = 0x0400;

    public static bool TryMoveToTrash(string path, nint ownerWindow = 0)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;

        var fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath))
            return false;

        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                var op = new ShFileOpStruct
                {
                    hwnd = ownerWindow,
                    wFunc = FoDelete,
                    pFrom = fullPath + "\0\0",
                    pTo = null,
                    fFlags = (ushort)(FofAllowUndo | FofNoConfirmation | FofSilent | FofNoErrorUi)
                };

                var result = SHFileOperationW(ref op);
                if (result == 0 && op.fAnyOperationsAborted == 0 && !File.Exists(fullPath))
                    return true;
            }
            catch (Exception error) when (error is ExternalException or IOException or UnauthorizedAccessException)
            {
                Trace.WriteLine($"RecycleBin attempt {attempt + 1} failed: {error.Message}");
            }

            if (attempt < 2)
                Thread.Sleep(attempt == 0 ? 40 : 90);
        }

        return false;
    }

    // Standard default alignment on Windows x64 (do NOT use Pack = 1 on x64).
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileOpStruct
    {
        public nint hwnd;
        public uint wFunc;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string pFrom;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? pTo;
        public ushort fFlags;
        public int fAnyOperationsAborted;
        public nint hNameMappings;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperationW(ref ShFileOpStruct fileOp);
}
