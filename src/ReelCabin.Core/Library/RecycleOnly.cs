using System.Runtime.InteropServices;

namespace ReelCabin.Core.Library;

/// <summary>
/// Sends a file or a folder to the Recycle Bin, or leaves it where it is. Windows says before each delete whether the
/// item goes to the bin, and a delete for good (a drive without a bin, an item too big for it) is called off there. So
/// unlike <see cref="RecycleBin"/>, which lets the person answer Windows' question, this one never deletes for good.
/// </summary>
internal static partial class RecycleOnly
{
    private const uint Silent = 0x0004;
    private const uint NoConfirmation = 0x0010;
    private const uint AllowUndo = 0x0040;
    private const uint NoErrorUi = 0x0400;
    private const uint WantNukeWarning = 0x4000;
    private const uint RecycleOnDelete = 0x00080000;
    private const uint EarlyFailure = 0x00100000;

    private const int Ok = 0;
    private const int Abort = unchecked((int)0x80004004);
    private const int SharingViolation = unchecked((int)0x80070020);
    private const int EngineSharingViolation = unchecked((int)0x80270027);

    private static readonly Guid FileOperationClass = new("3ad05575-8857-4850-9277-11b85bdb8e09");
    private static readonly Guid ShellItem = new("43826d1e-e718-42ee-bc55-a1e261c37bfe");

    public static RecycleResult Send(string path)
    {
        // The shell's file operation belongs on a thread with a single-threaded apartment, which pool threads are not.
        RecycleResult? result = null;
        var thread = new Thread(() => result = SendHere(path)) { IsBackground = true, Name = "Recycle Bin" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return result!;
    }

    private static RecycleResult SendHere(string path)
    {
        nint item = 0;
        object? shell = null;
        try
        {
            Check(SHCreateItemFromParsingName(path, 0, ShellItem, out item));
            shell = Activator.CreateInstance(Type.GetTypeFromCLSID(FileOperationClass, throwOnError: true)!)!;
            var operation = (IFileOperation)shell;
            var sink = new Sink();
            Check(operation.Advise(sink, out _));
            Check(operation.SetOperationFlags(
                AllowUndo | RecycleOnDelete | NoConfirmation | WantNukeWarning | Silent | NoErrorUi | EarlyFailure));
            Check(operation.DeleteItem(item, 0));
            var code = operation.PerformOperations();
            if (sink.Refused) return RecycleResult.Declined;
            if (sink.InBin) return RecycleResult.Recycled;

            if (code == Ok) code = sink.Code;
            return new RecycleResult(RecycleOutcome.Failed, code is SharingViolation or EngineSharingViolation
                ? "Couldn't delete the item: another program is using it. Close that program, then try again."
                : $"Windows couldn't move the item to the Recycle Bin (error 0x{code:X}).");
        }
        catch (Exception e) when (e is COMException or IOException or UnauthorizedAccessException or InvalidCastException)
        {
            return new RecycleResult(RecycleOutcome.Failed, $"Windows couldn't move the item to the Recycle Bin: {e.Message}");
        }
        finally
        {
            if (item != 0) Marshal.Release(item);
            if (shell is not null) Marshal.FinalReleaseComObject(shell);
        }
    }

    private static void Check(int code) => Marshal.ThrowExceptionForHR(code);

    /// <summary>Hears about the delete before and after it, and stops one that would not go to the bin.</summary>
    internal sealed class Sink : IFileOperationProgressSink
    {
        internal const uint ToRecycleBin = 0x80;

        /// <summary>Windows was about to delete for good.</summary>
        public bool Refused { get; private set; }

        /// <summary>Windows named the item's new place in the Recycle Bin.</summary>
        public bool InBin { get; private set; }

        public int Code { get; private set; }

        public int PreDeleteItem(uint flags, nint item)
        {
            if ((flags & ToRecycleBin) != 0) return Ok;

            Refused = true;
            return Abort;
        }

        public int PostDeleteItem(uint flags, nint item, int result, nint inBin)
        {
            Code = result;
            InBin = result >= 0 && inBin != 0;
            return Ok;
        }

        public int StartOperations() => Ok;

        public int FinishOperations(int result) => Ok;

        public int PreRenameItem(uint flags, nint item, nint name) => Ok;

        public int PostRenameItem(uint flags, nint item, nint name, int result, nint created) => Ok;

        public int PreMoveItem(uint flags, nint item, nint folder, nint name) => Ok;

        public int PostMoveItem(uint flags, nint item, nint folder, nint name, int result, nint created) => Ok;

        public int PreCopyItem(uint flags, nint item, nint folder, nint name) => Ok;

        public int PostCopyItem(uint flags, nint item, nint folder, nint name, int result, nint created) => Ok;

        public int PreNewItem(uint flags, nint folder, nint name) => Ok;

        public int PostNewItem(uint flags, nint folder, nint name, nint template, uint attributes, int result, nint created) => Ok;

        public int UpdateProgress(uint total, uint done) => Ok;

        public int ResetTimer() => Ok;

        public int PauseTimer() => Ok;

        public int ResumeTimer() => Ok;
    }

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SHCreateItemFromParsingName(string path, nint context, in Guid type, out nint item);

    // Both as in shobjidl_core.h, every method in its place.
    [ComImport, Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperation
    {
        [PreserveSig] int Advise(IFileOperationProgressSink sink, out uint cookie);
        [PreserveSig] int Unadvise(uint cookie);
        [PreserveSig] int SetOperationFlags(uint flags);
        [PreserveSig] int SetProgressMessage(nint message);
        [PreserveSig] int SetProgressDialog(nint dialog);
        [PreserveSig] int SetProperties(nint properties);
        [PreserveSig] int SetOwnerWindow(nint window);
        [PreserveSig] int ApplyPropertiesToItem(nint item);
        [PreserveSig] int ApplyPropertiesToItems(nint items);
        [PreserveSig] int RenameItem(nint item, nint name, nint sink);
        [PreserveSig] int RenameItems(nint items, nint name);
        [PreserveSig] int MoveItem(nint item, nint folder, nint name, nint sink);
        [PreserveSig] int MoveItems(nint items, nint folder);
        [PreserveSig] int CopyItem(nint item, nint folder, nint name, nint sink);
        [PreserveSig] int CopyItems(nint items, nint folder);
        [PreserveSig] int DeleteItem(nint item, nint sink);
        [PreserveSig] int DeleteItems(nint items);
        [PreserveSig] int NewItem(nint folder, uint attributes, nint name, nint template, nint sink);
        [PreserveSig] int PerformOperations();
    }

    [ComImport, Guid("04b0f1a7-9490-44bc-96e1-4296a31252e2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IFileOperationProgressSink
    {
        [PreserveSig] int StartOperations();
        [PreserveSig] int FinishOperations(int result);
        [PreserveSig] int PreRenameItem(uint flags, nint item, nint name);
        [PreserveSig] int PostRenameItem(uint flags, nint item, nint name, int result, nint created);
        [PreserveSig] int PreMoveItem(uint flags, nint item, nint folder, nint name);
        [PreserveSig] int PostMoveItem(uint flags, nint item, nint folder, nint name, int result, nint created);
        [PreserveSig] int PreCopyItem(uint flags, nint item, nint folder, nint name);
        [PreserveSig] int PostCopyItem(uint flags, nint item, nint folder, nint name, int result, nint created);
        [PreserveSig] int PreDeleteItem(uint flags, nint item);
        [PreserveSig] int PostDeleteItem(uint flags, nint item, int result, nint inBin);
        [PreserveSig] int PreNewItem(uint flags, nint folder, nint name);
        [PreserveSig] int PostNewItem(uint flags, nint folder, nint name, nint template, uint attributes, int result, nint created);
        [PreserveSig] int UpdateProgress(uint total, uint done);
        [PreserveSig] int ResetTimer();
        [PreserveSig] int PauseTimer();
        [PreserveSig] int ResumeTimer();
    }
}
