using System.Runtime.InteropServices;
using FileCaddie.App.Resources;
using FileCaddie.Core.Transfer;

namespace FileCaddie.App;

/// <summary>Turns values from Core into text for people.</summary>
internal static unsafe partial class Display
{
    /// <summary>A size such as "3.2 MB", in the units and number format of the user's Windows.</summary>
    public static string Size(long bytes)
    {
        const int length = 64;
        var buffer = stackalloc char[length];
        StrFormatByteSize(bytes, buffer, length);
        return new string(buffer);
    }

    public static string Conflict(ConflictKind kind) => kind switch
    {
        ConflictKind.ExistingFile => Strings.ConflictExistingFile,
        ConflictKind.ExistingFolder => Strings.ConflictExistingFolder,
        ConflictKind.DuplicateName => Strings.ConflictDuplicateName,
        ConflictKind.SameFile => Strings.ConflictSameFile,
        _ => "",
    };

    public static string Choice(ConflictChoice choice) => choice switch
    {
        ConflictChoice.Skip => Strings.ChoiceSkip,
        ConflictChoice.Rename => Strings.ChoiceRename,
        _ => Strings.ChoiceReplace,
    };

    public static string Status(FileStatus status) => status switch
    {
        FileStatus.Skipped => Strings.StatusSkipped,
        FileStatus.Cancelled => Strings.StatusCancelled,
        FileStatus.OriginalKept => Strings.StatusOriginalKept,
        _ => Strings.StatusFailed,
    };

    public static string Reason(Reason reason) => reason switch
    {
        Core.Transfer.Reason.None => "",
        Core.Transfer.Reason.ChosenSkip => Strings.ReasonChosenSkip,
        Core.Transfer.Reason.Cancelled => Strings.ReasonCancelled,
        Core.Transfer.Reason.SourceMissing => Strings.ReasonSourceMissing,
        Core.Transfer.Reason.AccessDenied => Strings.ReasonAccessDenied,
        Core.Transfer.Reason.InUse => Strings.ReasonInUse,
        Core.Transfer.Reason.DiskFull => Strings.ReasonDiskFull,
        Core.Transfer.Reason.VerifyFailed => Strings.ReasonVerifyFailed,
        Core.Transfer.Reason.DestinationInsideSource => Strings.ReasonDestinationInsideSource,
        Core.Transfer.Reason.DestinationExists => Strings.ReasonDestinationExists,
        Core.Transfer.Reason.DestinationIsFile => Strings.ReasonDestinationIsFile,
        Core.Transfer.Reason.DestinationUnavailable => Strings.ReasonDestinationUnavailable,
        Core.Transfer.Reason.AlreadyThere => Strings.ReasonAlreadyThere,
        Core.Transfer.Reason.LinkNotFollowed => Strings.ReasonLinkNotFollowed,
        Core.Transfer.Reason.IncludedInFolder => Strings.ReasonIncludedInFolder,
        Core.Transfer.Reason.NameNotSupported => Strings.ReasonNameNotSupported,
        Core.Transfer.Reason.PathTooLong => Strings.ReasonPathTooLong,
        Core.Transfer.Reason.ChangedSinceMove => Strings.ReasonChangedSinceMove,
        Core.Transfer.Reason.OriginalNotDeleted => Strings.ReasonOriginalNotDeleted,
        Core.Transfer.Reason.Interrupted => Strings.ReasonInterrupted,
        _ => Strings.ReasonOther,
    };

    [LibraryImport("shlwapi", EntryPoint = "StrFormatByteSizeW")]
    private static partial char* StrFormatByteSize(long bytes, char* buffer, uint length);
}
