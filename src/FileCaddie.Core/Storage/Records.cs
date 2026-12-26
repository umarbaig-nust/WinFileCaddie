using FileCaddie.Core.Transfer;

namespace FileCaddie.Core.Storage;

public sealed record Basket(long Id, string Name, DateTime CreatedAtUtc, int ItemCount);

/// <param name="Size">Size when added, or null for a folder.</param>
/// <param name="ModifiedUtc">Modified date when added.</param>
public sealed record BasketItem(
    long Id,
    long BasketId,
    string Path,
    bool IsFolder,
    long? Size,
    DateTime ModifiedUtc,
    DateTime AddedAtUtc);

public enum ItemState { Unchanged, Changed, Missing }

public sealed record CheckedItem(BasketItem Item, ItemState State);

public sealed record AddItemsResult(int Added, int AlreadyInBasket, IReadOnlyList<string> NotFound);

public enum ActionType { Copy, Move, Zip, Undo }

public enum ActionStatus { Running, Completed, Cancelled, Incomplete }

public sealed record ActionRecord(long Id, long? BasketId, ActionType Type, DateTime StartedAtUtc, ActionStatus Status)
{
    /// <summary>Names this action's temporary files, so they can be removed if the run is killed.</summary>
    internal string RunTag => $"{Id}-{StartedAtUtc.Ticks}";
}

public sealed record ActionFileRecord(
    long Id,
    long ActionId,
    string Source,
    string? Destination,
    string? Hash,
    FileStatus Status,
    Reason Reason,
    long? Size,
    DateTime? ModifiedUtc);

/// <summary>The database was written by a newer version of FileCaddie.</summary>
public sealed class DatabaseTooNewException() : Exception("The database was created by a newer version of FileCaddie.");

public sealed class BasketNameTakenException(string name) : Exception($"There already is a basket named \"{name}\".");
