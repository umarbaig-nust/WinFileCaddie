namespace FileCaddie.Core.Transfer;

public enum TransferMode { Copy, Move }

public enum ConflictChoice { Skip, Rename, Replace }

public enum ConflictKind
{
    None,

    /// <summary>A file with this name is already in the destination.</summary>
    ExistingFile,

    /// <summary>A folder with this name is already in the destination.</summary>
    ExistingFolder,

    /// <summary>Another item in the same transfer uses this name.</summary>
    DuplicateName,

    /// <summary>The file is being copied to the folder it is already in.</summary>
    SameFile,
}

/// <summary>Why a file was skipped or failed. The app turns these into text.</summary>
public enum Reason
{
    None,
    ChosenSkip,
    Cancelled,
    SourceMissing,
    AccessDenied,
    InUse,
    DiskFull,
    VerifyFailed,
    DestinationInsideSource,
    DestinationExists,
    DestinationIsFile,
    DestinationUnavailable,
    AlreadyThere,
    LinkNotFollowed,
    IncludedInFolder,
    NameNotSupported,
    PathTooLong,
    ChangedSinceMove,
    OriginalNotDeleted,
    Interrupted,
    Other,
}

public enum FileStatus
{
    Pending,
    Copied,
    Moved,
    Zipped,
    FolderCreated,
    Undone,
    Skipped,
    Failed,
    Cancelled,

    /// <summary>Copied and verified, but the original could not be deleted, so both exist.</summary>
    OriginalKept,
}

public sealed record PlannedFile(
    int Index,
    string Source,
    string Destination,
    long Size,
    DateTime ModifiedUtc,
    ConflictKind Conflict)
{
    /// <summary>
    /// Replace is only offered for a file already in the destination. Replacing another item of the
    /// same transfer, a folder, or the file itself would lose data.
    /// </summary>
    public bool CanReplace => Conflict == ConflictKind.ExistingFile;
}

public sealed record PlannedFolder(string Source, string Destination);

/// <summary>An item that is left out of the transfer, with the reason.</summary>
public sealed record PlanProblem(string Source, FileStatus Status, Reason Reason, string? Detail = null);

/// <summary>Everything a transfer would do. Building one only reads the disk.</summary>
public sealed record TransferPlan(
    TransferMode Mode,
    string DestinationFolder,
    IReadOnlyList<PlannedFile> Files,
    IReadOnlyList<PlannedFolder> Folders,
    IReadOnlyList<PlanProblem> Problems,
    long BytesToWrite,
    long? FreeBytes)
{
    public long TotalBytes => Files.Sum(f => f.Size);

    public IEnumerable<PlannedFile> Conflicts => Files.Where(f => f.Conflict != ConflictKind.None);

    public bool MayRunOutOfSpace => FreeBytes is { } free && BytesToWrite > free;
}

/// <summary>A planned file with its conflict settled.</summary>
public sealed record ResolvedFile(PlannedFile File, ConflictChoice? Choice, string Destination);

public sealed record ResolvedTransfer(
    TransferMode Mode,
    IReadOnlyList<ResolvedFile> Files,
    IReadOnlyList<PlannedFolder> Folders,
    IReadOnlyList<PlanProblem> Problems);

public sealed record FileResult(string Source, string? Destination, FileStatus Status)
{
    /// <summary>Position in <see cref="ResolvedTransfer.Files"/>, or null for folders and planning problems.</summary>
    public int? Index { get; init; }
    public Reason Reason { get; init; }
    public string? Detail { get; init; }
    public string? Hash { get; init; }
    public long? Size { get; init; }
    public DateTime? ModifiedUtc { get; init; }
}

public sealed record TransferProgress(int FilesDone, int FileCount, long BytesDone, long TotalBytes, string? CurrentFile);

public sealed record TransferReport(IReadOnlyList<FileResult> Results, bool WasCancelled)
{
    public int Count(FileStatus status) => Results.Count(r => r.Status == status);
}
