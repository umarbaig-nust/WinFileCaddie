namespace FileCaddie.Core.Transfer;

internal static class Errors
{
    public const int FileNotFound = 2;
    public const int PathNotFound = 3;
    public const int AccessDenied = 5;
    public const int NotSameDevice = 17;
    public const int WriteProtected = 19;
    public const int NotReady = 21;
    public const int SharingViolation = 32;
    public const int LockViolation = 33;
    public const int HandleDiskFull = 39;
    public const int BadNetworkPath = 53;
    public const int NetworkNameDeleted = 64;
    public const int BadNetworkName = 67;
    public const int FileExists = 80;
    public const int DiskFull = 112;
    public const int AlreadyExists = 183;
    public const int NameTooLong = 206;
    public const int RequestAborted = 1235;

    public static IOException Create(int win32Error, string path)
    {
        var message = new System.ComponentModel.Win32Exception(win32Error).Message;
        return new IOException($"{message} ({path})", unchecked((int)0x80070000) | win32Error);
    }

    /// <summary>The Win32 error behind an exception, or 0 if there is none.</summary>
    public static int Code(Exception ex) =>
        ((ex.HResult >> 16) & 0xFFFF) == 0x8007 ? ex.HResult & 0xFFFF : 0;

    public static bool IsAlreadyExists(Exception ex) => Code(ex) is AlreadyExists or FileExists;

    public static Reason ToReason(Exception ex, Reason whenNotFound) => ex switch
    {
        TransferException t => t.Reason,
        PathTooLongException => Reason.PathTooLong,
        _ => Code(ex) switch
        {
            FileNotFound or PathNotFound => whenNotFound,
            AccessDenied or WriteProtected => Reason.AccessDenied,
            SharingViolation or LockViolation => Reason.InUse,
            DiskFull or HandleDiskFull => Reason.DiskFull,
            AlreadyExists or FileExists => Reason.DestinationExists,
            NameTooLong => Reason.PathTooLong,
            NotReady or BadNetworkPath or BadNetworkName or NetworkNameDeleted => Reason.DestinationUnavailable,
            _ => Reason.Other,
        },
    };
}

/// <summary>A failure FileCaddie detected itself, rather than one Windows reported.</summary>
internal sealed class TransferException(Reason reason) : Exception(reason.ToString())
{
    public Reason Reason { get; } = reason;
}
