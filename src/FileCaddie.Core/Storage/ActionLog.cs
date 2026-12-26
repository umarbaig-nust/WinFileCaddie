using FileCaddie.Core.Transfer;

namespace FileCaddie.Core.Storage;

public sealed partial class BasketStore
{
    public IReadOnlyList<ActionRecord> GetActions()
    {
        lock (_lock)
        {
            return ReadActions("");
        }
    }

    public IReadOnlyList<ActionFileRecord> GetActionFiles(long actionId)
    {
        lock (_lock)
        {
            return Query(
                """
                SELECT id, action_id, source, destination, hash, result, size, modified_at
                FROM ActionFile WHERE action_id = $id ORDER BY id
                """,
                r =>
                {
                    var (status, reason) = ParseResult(r.GetString(5));
                    return new ActionFileRecord(
                        r.GetInt64(0), r.GetInt64(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3),
                        r.IsDBNull(4) ? null : r.GetString(4), status, reason, r.IsDBNull(6) ? null : r.GetInt64(6),
                        r.IsDBNull(7) ? null : Date(r.GetString(7)));
                },
                ("$id", actionId));
        }
    }

    /// <summary>
    /// Records an action and everything it is about to do. Returns the row of each file, so that a run
    /// that gets killed still leaves a full list of what was planned.
    /// </summary>
    internal (ActionRecord Action, long[] FileIds) StartAction(long? basketId, ActionType type, IEnumerable<FileResult> planned)
    {
        lock (_lock)
        {
            using var transaction = _connection.BeginTransaction();
            var now = DateTime.UtcNow;
            var id = Insert(
                """INSERT INTO "Action" (basket_id, type, started_at, status) VALUES ($basket, $type, $now, $status)""",
                ("$basket", basketId), ("$type", Name(type)), ("$now", Text(now)), ("$status", Name(ActionStatus.Running)));
            var fileIds = planned.Select(file => InsertFile(id, file)).ToArray();
            transaction.Commit();
            return (new(id, basketId, type, now, ActionStatus.Running), fileIds);
        }
    }

    internal void AddResult(long actionId, FileResult result)
    {
        lock (_lock)
        {
            InsertFile(actionId, result);
        }
    }

    internal void UpdateResult(long fileId, FileResult result)
    {
        lock (_lock)
        {
            Execute(
                """
                UPDATE ActionFile SET destination = $destination, hash = $hash, result = $result, size = $size, modified_at = $modified
                WHERE id = $id
                """,
                [("$id", fileId), .. FileParameters(result)]);
        }
    }

    internal void FinishAction(long actionId, ActionStatus status)
    {
        lock (_lock)
        {
            Execute("""UPDATE "Action" SET status = $status WHERE id = $id""", ("$status", Name(status)), ("$id", actionId));
        }
    }

    /// <summary>The most recent move that moved any file, even if it has been undone since.</summary>
    internal ActionRecord? GetLastMove()
    {
        lock (_lock)
        {
            return ReadActions(
                """
                WHERE id = (
                    SELECT MAX(a.id) FROM "Action" a
                    WHERE a.type = $move AND EXISTS (
                        SELECT 1 FROM ActionFile f WHERE f.action_id = a.id AND f.result IN ($moved, $undone)))
                """,
                ("$move", Name(ActionType.Move)), ("$moved", Name(FileStatus.Moved)), ("$undone", Name(FileStatus.Undone)))
                .SingleOrDefault();
        }
    }

    internal bool HasFilesToUndo(long moveId)
    {
        lock (_lock)
        {
            return Query(
                "SELECT EXISTS (SELECT 1 FROM ActionFile WHERE action_id = $id AND result = $moved)",
                r => r.GetBoolean(0), ("$id", moveId), ("$moved", Name(FileStatus.Moved)))[0];
        }
    }

    internal void MarkUndone(long fileId)
    {
        lock (_lock)
        {
            Execute("UPDATE ActionFile SET result = $undone WHERE id = $id", ("$undone", Name(FileStatus.Undone)), ("$id", fileId));
        }
    }

    internal IReadOnlyList<ActionRecord> GetRunningActions()
    {
        lock (_lock)
        {
            return ReadActions("WHERE status = $status", ("$status", Name(ActionStatus.Running)));
        }
    }

    /// <summary>
    /// Points basket items at the new location of files and folders that moved, in every basket.
    /// Folders that were merged into an existing one are left alone: their new folder also holds
    /// files that were never in the basket.
    /// </summary>
    internal void FollowMoves(IEnumerable<FileResult> results)
    {
        var moves = new Dictionary<string, FileResult>(StringComparer.OrdinalIgnoreCase);
        foreach (var result in results)
        {
            if (result.Destination is not null &&
                (result.Status == FileStatus.Moved ||
                (result.Status == FileStatus.FolderCreated && !Directory.Exists(result.Source))))
            {
                moves[result.Source] = result;
            }
        }

        if (moves.Count == 0)
        {
            return;
        }

        lock (_lock)
        {
            using var transaction = _connection.BeginTransaction();
            var items = ReadItems("");
            var known = items.Select(i => (i.BasketId, i.Path.ToUpperInvariant())).ToHashSet();
            foreach (var item in items)
            {
                if (!moves.TryGetValue(item.Path, out var move) || Inspect(move.Destination!) is not { } now)
                {
                    continue;
                }

                if (!known.Add((item.BasketId, now.Path.ToUpperInvariant())))
                {
                    Execute("DELETE FROM Item WHERE id = $id", ("$id", item.Id));
                    continue;
                }

                Execute(
                    "UPDATE Item SET path = $path, size = $size, modified_at = $modified WHERE id = $id",
                    ("$path", now.Path), ("$size", now.Size), ("$modified", Text(now.Modified)), ("$id", item.Id));
            }

            transaction.Commit();
        }
    }

    private long InsertFile(long actionId, FileResult file) => Insert(
        """
        INSERT INTO ActionFile (action_id, source, destination, hash, result, size, modified_at)
        VALUES ($action, $source, $destination, $hash, $result, $size, $modified)
        """,
        [("$action", actionId), ("$source", file.Source), .. FileParameters(file)]);

    private static (string, object?)[] FileParameters(FileResult file) =>
    [
        ("$destination", file.Destination),
        ("$hash", file.Hash),
        ("$result", file.Reason == Reason.None ? Name(file.Status) : $"{Name(file.Status)}:{Name(file.Reason)}"),
        ("$size", file.Size),
        ("$modified", file.ModifiedUtc is { } modified ? Text(modified) : null),
    ];

    private List<ActionRecord> ReadActions(string where, params (string, object?)[] parameters) => Query(
        $"""SELECT id, basket_id, type, started_at, status FROM "Action" {where} ORDER BY id""",
        r => new ActionRecord(
            r.GetInt64(0), r.IsDBNull(1) ? null : r.GetInt64(1), Enum.Parse<ActionType>(r.GetString(2), ignoreCase: true),
            Date(r.GetString(3)), Enum.Parse<ActionStatus>(r.GetString(4), ignoreCase: true)),
        parameters);

    /// <summary>Results are stored as "moved" or, with a reason, "failed:inuse".</summary>
    private static (FileStatus, Reason) ParseResult(string text)
    {
        var parts = text.Split(':');
        return (Enum.Parse<FileStatus>(parts[0], ignoreCase: true),
            parts.Length > 1 ? Enum.Parse<Reason>(parts[1], ignoreCase: true) : Reason.None);
    }

    private static string Name<T>(T value) where T : struct, Enum => value.ToString().ToLowerInvariant();
}
