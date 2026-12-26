using FileCaddie.Core.Storage;
using FileCaddie.Core.Transfer;

namespace FileCaddie.Core;

public sealed partial class BasketRunner
{
    public ZipPlan PlanZip(long basketId, CancellationToken ct = default) =>
        BasketZipper.Plan(store.GetItems(basketId).Select(i => i.Path), ct);

    public ActionOutcome Zip(
        long basketId,
        ZipPlan plan,
        string archivePath,
        bool replace,
        IProgress<TransferProgress>? progress = null,
        CancellationToken ct = default)
    {
        var pending = plan.Files.Select(f =>
            new FileResult(f.Source, Path.Combine(archivePath, f.Name), FileStatus.Pending) { Size = f.Size, ModifiedUtc = f.ModifiedUtc });
        return RunLogged(basketId, ActionType.Zip, pending, progress, null,
            options => new BasketZipper(_operations).Write(plan, archivePath, replace, options, ct));
    }

    /// <summary>Whether the most recent move still has files that can go back.</summary>
    public bool CanUndoLastMove() => store.GetLastMove() is { } move && store.HasFilesToUndo(move.Id);

    /// <summary>
    /// Moves the files of the last move back, if they are unchanged and their old location is free.
    /// The others stay where they are and are reported. Can be repeated for those later.
    /// </summary>
    public ActionOutcome UndoLastMove(IProgress<TransferProgress>? progress = null, CancellationToken ct = default)
    {
        var move = store.GetLastMove() ?? throw new InvalidOperationException("There is no move to undo.");
        var log = store.GetActionFiles(move.Id);
        var files = new List<ResolvedFile>();
        var originals = new List<ActionFileRecord>();
        var problems = new List<PlanProblem>();
        foreach (var file in log.Where(f => f is { Status: FileStatus.Moved, Destination: not null }))
        {
            var reason = ct.IsCancellationRequested ? Reason.Cancelled : CheckUndo(file, ct);
            if (reason != Reason.None)
            {
                var status = reason == Reason.Cancelled ? FileStatus.Cancelled : FileStatus.Skipped;
                problems.Add(new(file.Destination!, status, reason));
                continue;
            }

            var planned = new PlannedFile(
                files.Count, file.Destination!, file.Source, file.Size ?? 0, file.ModifiedUtc ?? default, ConflictKind.None);
            files.Add(new(planned, null, file.Source));
            originals.Add(file);
        }

        // Only folders that the move itself created are cleaned up, and only once they are empty.
        var folders = log
            .Where(f => f is { Status: FileStatus.FolderCreated, Destination: not null })
            .Select(f => new PlannedFolder(f.Destination!, f.Source))
            .ToList();
        var transfer = new ResolvedTransfer(TransferMode.Move, files, folders, problems);
        return RunLogged(
            move.BasketId, ActionType.Undo, Pending(transfer), progress,
            (index, result) =>
            {
                if (result.Status == FileStatus.Moved)
                {
                    store.MarkUndone(originals[index].Id);
                }
            },
            options => new TransferEngine(_operations).Run(transfer, options, ct));
    }

    private Reason CheckUndo(ActionFileRecord file, CancellationToken ct)
    {
        try
        {
            var now = new FileInfo(file.Destination!);
            if (!now.Exists)
            {
                return Reason.SourceMissing;
            }

            if (Path.Exists(file.Source))
            {
                return Reason.DestinationExists;
            }

            // A move within one drive never reads the file, so there is no hash to compare then.
            var unchanged = now.Length == file.Size && now.LastWriteTimeUtc == file.ModifiedUtc &&
                (file.Hash is null || _operations.HashFile(now.FullName, null, ct) == file.Hash);
            return unchanged ? Reason.None : Reason.ChangedSinceMove;
        }
        catch (OperationCanceledException)
        {
            return Reason.Cancelled;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Errors.ToReason(ex, Reason.SourceMissing);
        }
    }
}
