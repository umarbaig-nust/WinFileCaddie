using FileCaddie.Core.Storage;
using FileCaddie.Core.Transfer;
using Microsoft.Data.Sqlite;

namespace FileCaddie.Core;

/// <param name="LogIncomplete">The files were handled, but not all results could be saved.</param>
public sealed record ActionOutcome(ActionRecord Action, TransferReport Report, bool LogIncomplete);

/// <summary>Runs baskets through the transfer engine and keeps the action log up to date.</summary>
public sealed partial class BasketRunner(BasketStore store, FileOperations? operations = null)
{
    private readonly FileOperations _operations = operations ?? new FileOperations();

    public TransferPlan Plan(long basketId, string destination, TransferMode mode, CancellationToken ct = default) =>
        new TransferPlanner(_operations).Plan(store.GetItems(basketId).Select(i => i.Path), destination, mode, ct);

    public ActionOutcome Run(
        long basketId,
        TransferPlan plan,
        Func<PlannedFile, ConflictChoice> choose,
        IProgress<TransferProgress>? progress = null,
        CancellationToken ct = default)
    {
        var transfer = ConflictResolver.Resolve(plan, choose);
        var type = plan.Mode == TransferMode.Copy ? ActionType.Copy : ActionType.Move;
        return RunLogged(basketId, type, Pending(transfer), progress, null,
            options => new TransferEngine(_operations).Run(transfer, options, ct));
    }

    /// <summary>
    /// Closes actions that were cut short by a crash or power loss: removes their temporary files,
    /// records what did finish, and marks them incomplete. Call once at launch.
    /// </summary>
    public IReadOnlyList<ActionRecord> RecoverInterrupted()
    {
        var recovered = new List<ActionRecord>();
        foreach (var action in store.GetRunningActions())
        {
            var files = store.GetActionFiles(action.Id);
            RemoveTemporaryFiles(action, files);

            foreach (var file in files.Where(f => f.Status == FileStatus.Pending))
            {
                // A rename can finish just before the kill, without its result being saved.
                var moved = action.Type is ActionType.Move or ActionType.Undo && HasMoved(file);
                store.UpdateResult(file.Id, new(file.Source, file.Destination, moved ? FileStatus.Moved : FileStatus.Failed)
                {
                    Reason = moved ? Reason.None : Reason.Interrupted,
                    Size = file.Size,
                    ModifiedUtc = file.ModifiedUtc,
                });
            }

            if (action.Type == ActionType.Undo && store.GetLastMove() is { } move)
            {
                // An undo that was cut short may have files whose original entry still says "moved".
                var returned = store.GetActionFiles(action.Id)
                    .Where(f => f.Status == FileStatus.Moved)
                    .Select(f => f.Source)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var original in store.GetActionFiles(move.Id)
                    .Where(f => f.Status == FileStatus.Moved && f.Destination is not null && returned.Contains(f.Destination)))
                {
                    store.MarkUndone(original.Id);
                }
            }

            store.FollowMoves(store.GetActionFiles(action.Id).Select(f => new FileResult(f.Source, f.Destination, f.Status)));
            store.FinishAction(action.Id, ActionStatus.Incomplete);
            recovered.Add(action with { Status = ActionStatus.Incomplete });
        }

        return recovered;
    }

    /// <summary>Runs work while saving each result the moment it is final.</summary>
    /// <param name="onSaved">Called with the index of each planned file after its result is saved.</param>
    private ActionOutcome RunLogged(
        long? basketId,
        ActionType type,
        IEnumerable<FileResult> pending,
        IProgress<TransferProgress>? progress,
        Action<int, FileResult>? onSaved,
        Func<TransferOptions, TransferReport> work)
    {
        var (action, fileIds) = store.StartAction(basketId, type, pending);
        var logIncomplete = false;
        void Save(Action write)
        {
            try
            {
                write();
            }
            catch (SqliteException)
            {
                // The files matter more than the log: a full system drive must not stop a transfer halfway.
                logIncomplete = true;
            }
        }

        var report = work(new TransferOptions
        {
            RunTag = action.RunTag,
            Progress = progress,
            OnResult = result => Save(() =>
            {
                if (result.Index is { } index)
                {
                    store.UpdateResult(fileIds[index], result);
                    onSaved?.Invoke(index, result);
                }
                else
                {
                    store.AddResult(action.Id, result);
                }
            }),
        });

        var status = report.WasCancelled ? ActionStatus.Cancelled : ActionStatus.Completed;
        Save(() => store.FollowMoves(report.Results));
        Save(() => store.FinishAction(action.Id, status));
        return new(action with { Status = status }, report, logIncomplete);
    }

    private static IEnumerable<FileResult> Pending(ResolvedTransfer transfer) => transfer.Files.Select(f =>
        new FileResult(f.File.Source, f.Destination, FileStatus.Pending) { Size = f.File.Size, ModifiedUtc = f.File.ModifiedUtc });

    private static bool HasMoved(ActionFileRecord file)
    {
        var target = new FileInfo(file.Destination!);
        return !Path.Exists(file.Source) && target.Exists && target.Length == file.Size &&
            // FAT drives store dates in steps of two seconds.
            file.ModifiedUtc is { } modified && (target.LastWriteTimeUtc - modified).Duration() <= TimeSpan.FromSeconds(2);
    }

    private static void RemoveTemporaryFiles(ActionRecord action, IEnumerable<ActionFileRecord> files)
    {
        var folders = files
            .Where(f => f.Destination is not null)
            .Select(f => NearestFolder(f.Destination!))
            .OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in folders)
        {
            try
            {
                foreach (var file in Directory.GetFiles(folder, TransferEngine.TemporaryFilePrefix(action.RunTag) + "*.tmp"))
                {
                    File.SetAttributes(file, FileAttributes.Normal);
                    File.Delete(file);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The drive may be unplugged. A leftover has an obvious name and holds no unique data.
            }
        }
    }

    private static string? NearestFolder(string path)
    {
        var folder = Path.GetDirectoryName(path);
        while (folder is not null && !Directory.Exists(folder))
        {
            folder = Path.GetDirectoryName(folder);
        }

        return folder;
    }
}
