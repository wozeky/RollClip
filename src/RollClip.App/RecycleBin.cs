using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace RollClip.App;

/// <summary>
/// Moves managed clip files to the Windows Recycle Bin using fail-closed COM IFileOperation
/// (FOFX_RECYCLEONDELETE + IFileOperationProgressSink) on an STA thread.
/// Aborts in PreDeleteItem if Windows would permanently delete instead of recycling.
/// </summary>
internal static class RecycleBin
{
    private const uint FofSilent = 0x00000004;
    private const uint FofNoConfirmation = 0x00000010;
    private const uint FofAllowUndo = 0x00000040;
    private const uint FofNoErrorUi = 0x00000400;
    private const uint FofxRecycleOnDelete = 0x00080000;
    private const uint FofxEarlyFailure = 0x00100000;
    private const uint FofxAddUndoRecord = 0x20000000;
    private const uint TsfDeleteRecycleIfPossible = 0x00000080;
    private const int SOk = 0;
    private const int EAbort = unchecked((int)0x80004004);

    private static readonly Guid ClsidFileOperation = new("3ad05575-8857-4850-9277-11b85bdb8e09");
    private static readonly Guid IidShellItem = new("43826d1e-e718-42ee-bc55-a1e261c37bfe");

    public static bool TryMoveToTrash(string path, nint ownerWindow = 0)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;

        var fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath))
            return false;

        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (RunOnStaThread(() => TryMoveToTrashCore(fullPath, ownerWindow)))
                return true;

            if (!File.Exists(fullPath))
                return false;

            if (attempt < 2)
                Thread.Sleep(attempt == 0 ? 40 : 90);
        }

        return false;
    }

    private static bool RunOnStaThread(Func<bool> action)
    {
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
            return action();

        var result = false;
        var thread = new Thread(() => result = action())
        {
            IsBackground = true,
            Name = "RollClip.RecycleBin.STA"
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return result;
    }

    private static bool TryMoveToTrashCore(string fullPath, nint ownerWindow)
    {
        IFileOperation? fileOp = null;
        IShellItem? item = null;
        uint cookie = 0;
        var advised = false;
        try
        {
            var comType = Type.GetTypeFromCLSID(ClsidFileOperation);
            if (comType is null || Activator.CreateInstance(comType) is not IFileOperation created)
                return false;
            fileOp = created;

            var sink = new RecycleGuardSink();
            if (fileOp.Advise(sink, out cookie) != SOk)
                return false;
            advised = true;

            if (ownerWindow != 0)
                _ = fileOp.SetOwnerWindow(ownerWindow);

            var flags = FofSilent | FofNoConfirmation | FofAllowUndo | FofNoErrorUi |
                FofxRecycleOnDelete | FofxEarlyFailure | FofxAddUndoRecord;
            if (fileOp.SetOperationFlags(flags) != SOk)
                return false;

            var iid = IidShellItem;
            if (SHCreateItemFromParsingName(fullPath, 0, ref iid, out item) != SOk || item is null)
                return false;

            if (fileOp.DeleteItem(item, null) != SOk)
                return false;

            var hr = fileOp.PerformOperations();
            var abortedHr = fileOp.GetAnyOperationsAborted(out var aborted);
            return hr == SOk && abortedHr == SOk && !aborted && sink.Recycled && !File.Exists(fullPath);
        }
        catch (Exception error) when (error is ExternalException or IOException or UnauthorizedAccessException or InvalidCastException)
        {
            Trace.WriteLine($"RecycleBin IFileOperation failed: {error.Message}");
            return false;
        }
        finally
        {
            if (advised && fileOp is not null)
            {
                try { _ = fileOp.Unadvise(cookie); }
                catch (Exception error) when (error is ExternalException) { }
            }
            if (item is not null && Marshal.IsComObject(item))
                Marshal.FinalReleaseComObject(item);
            if (fileOp is not null && Marshal.IsComObject(fileOp))
                Marshal.FinalReleaseComObject(fileOp);
        }
    }

    private sealed class RecycleGuardSink : IFileOperationProgressSink
    {
        public bool Recycled { get; private set; }

        public int StartOperations() => SOk;
        public int FinishOperations(int hrResult) => SOk;
        public int PreRenameItem(uint dwFlags, IShellItem psiItem, string? pszNewName) => SOk;
        public int PostRenameItem(uint dwFlags, IShellItem psiItem, string? pszNewName, int hrRename, IShellItem? psiNewlyCreated) => SOk;
        public int PreMoveItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, string? pszNewName) => SOk;
        public int PostMoveItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, string? pszNewName, int hrMove, IShellItem? psiNewlyCreated) => SOk;
        public int PreCopyItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, string? pszNewName) => SOk;
        public int PostCopyItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, string? pszNewName, int hrCopy, IShellItem? psiNewlyCreated) => SOk;

        public int PreDeleteItem(uint dwFlags, IShellItem psiItem)
        {
            // Hard invariant: abort before Windows can permanently delete a file when Recycle Bin is unavailable or bypassed.
            if ((dwFlags & TsfDeleteRecycleIfPossible) == 0)
                return EAbort;
            return SOk;
        }

        public int PostDeleteItem(uint dwFlags, IShellItem psiItem, int hrDelete, IShellItem? psiNewlyCreated)
        {
            Recycled = hrDelete >= 0 && psiNewlyCreated is not null;
            return SOk;
        }

        public int PreNewItem(uint dwFlags, IShellItem psiDestinationFolder, string? pszNewName) => SOk;
        public int PostNewItem(uint dwFlags, IShellItem psiDestinationFolder, string? pszNewName, string? pszTemplateName, uint dwFileAttributes, int hrNew, IShellItem? psiNewItem) => SOk;
        public int UpdateProgress(uint iWorkTotal, uint iWorkSoFar) => SOk;
        public int ResetTimer() => SOk;
        public int PauseTimer() => SOk;
        public int ResumeTimer() => SOk;
    }

    [ComImport]
    [Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
    }

    [ComImport]
    [Guid("04b0f1a7-9490-44bc-96e1-4296a31252e2")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperationProgressSink
    {
        [PreserveSig] int StartOperations();
        [PreserveSig] int FinishOperations(int hrResult);
        [PreserveSig] int PreRenameItem(uint dwFlags, IShellItem psiItem, [MarshalAs(UnmanagedType.LPWStr)] string? pszNewName);
        [PreserveSig] int PostRenameItem(uint dwFlags, IShellItem psiItem, [MarshalAs(UnmanagedType.LPWStr)] string? pszNewName, int hrRename, IShellItem? psiNewlyCreated);
        [PreserveSig] int PreMoveItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string? pszNewName);
        [PreserveSig] int PostMoveItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string? pszNewName, int hrMove, IShellItem? psiNewlyCreated);
        [PreserveSig] int PreCopyItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string? pszNewName);
        [PreserveSig] int PostCopyItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string? pszNewName, int hrCopy, IShellItem? psiNewlyCreated);
        [PreserveSig] int PreDeleteItem(uint dwFlags, IShellItem psiItem);
        [PreserveSig] int PostDeleteItem(uint dwFlags, IShellItem psiItem, int hrDelete, IShellItem? psiNewlyCreated);
        [PreserveSig] int PreNewItem(uint dwFlags, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string? pszNewName);
        [PreserveSig] int PostNewItem(uint dwFlags, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string? pszNewName, [MarshalAs(UnmanagedType.LPWStr)] string? pszTemplateName, uint dwFileAttributes, int hrNew, IShellItem? psiNewItem);
        [PreserveSig] int UpdateProgress(uint iWorkTotal, uint iWorkSoFar);
        [PreserveSig] int ResetTimer();
        [PreserveSig] int PauseTimer();
        [PreserveSig] int ResumeTimer();
    }

    [ComImport]
    [Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperation
    {
        [PreserveSig] int Advise(IFileOperationProgressSink pfops, out uint pdwCookie);
        [PreserveSig] int Unadvise(uint dwCookie);
        [PreserveSig] int SetOperationFlags(uint dwOperationFlags);
        [PreserveSig] int SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string pszMessage);
        [PreserveSig] int SetProgressDialog(nint popd);
        [PreserveSig] int SetProperties(nint pproparray);
        [PreserveSig] int SetOwnerWindow(nint hwndParent);
        [PreserveSig] int ApplyPropertiesToItem(IShellItem psiItem);
        [PreserveSig] int ApplyPropertiesToItems(nint punkItems);
        [PreserveSig] int RenameItem(IShellItem psiItem, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName, IFileOperationProgressSink? pfopsItem);
        [PreserveSig] int RenameItems(nint punkItems, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName);
        [PreserveSig] int MoveItem(IShellItem psiItem, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName, IFileOperationProgressSink? pfopsItem);
        [PreserveSig] int MoveItems(nint punkItems, IShellItem psiDestinationFolder);
        [PreserveSig] int CopyItem(IShellItem psiItem, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string pszCopyName, IFileOperationProgressSink? pfopsItem);
        [PreserveSig] int CopyItems(nint punkItems, IShellItem psiDestinationFolder);
        [PreserveSig] int DeleteItem(IShellItem psiItem, IFileOperationProgressSink? pfopsItem);
        [PreserveSig] int DeleteItems(nint punkItems);
        [PreserveSig] int NewItem(IShellItem psiDestinationFolder, uint dwFileAttributes, [MarshalAs(UnmanagedType.LPWStr)] string pszName, [MarshalAs(UnmanagedType.LPWStr)] string pszTemplateName, IFileOperationProgressSink? pfopsItem);
        [PreserveSig] int PerformOperations();
        [PreserveSig] int GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool pfAnyOperationsAborted);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(
        [MarshalAs(UnmanagedType.LPWStr)] string pszPath,
        nint pbc,
        ref Guid riid,
        out IShellItem? ppv);
}
