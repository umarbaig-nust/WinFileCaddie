using System.Globalization;
using FileCaddie.Core.Transfer;
using Microsoft.Data.Sqlite;

namespace FileCaddie.Core.Storage;

/// <summary>Baskets, items and the action log in one SQLite file. Safe to use from several threads.</summary>
public sealed partial class BasketStore : IDisposable
{
    /// <summary>One script per schema version. Released scripts must never change; append new ones.</summary>
    private static readonly string[] Migrations =
    [
        """
        CREATE TABLE Basket (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            name TEXT NOT NULL,
            created_at TEXT NOT NULL
        );
        CREATE TABLE Item (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            basket_id INTEGER NOT NULL REFERENCES Basket(id) ON DELETE CASCADE,
            path TEXT NOT NULL,
            is_folder INTEGER NOT NULL,
            size INTEGER,
            modified_at TEXT NOT NULL,
            added_at TEXT NOT NULL,
            UNIQUE (basket_id, path)
        );
        CREATE TABLE "Action" (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            basket_id INTEGER REFERENCES Basket(id) ON DELETE SET NULL,
            type TEXT NOT NULL,
            started_at TEXT NOT NULL,
            status TEXT NOT NULL
        );
        CREATE INDEX ActionBasket ON "Action"(basket_id);
        CREATE TABLE ActionFile (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            action_id INTEGER NOT NULL REFERENCES "Action"(id) ON DELETE CASCADE,
            source TEXT NOT NULL,
            destination TEXT,
            hash TEXT,
            result TEXT NOT NULL,
            size INTEGER,
            modified_at TEXT
        );
        CREATE INDEX ActionFileAction ON ActionFile(action_id);
        """,
    ];

    private readonly Lock _lock = new();
    private readonly SqliteConnection _connection;

    public BasketStore(string databasePath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(databasePath))!);
        _connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            ForeignKeys = true,
            Pooling = false,
        }.ToString());
        try
        {
            _connection.Open();
            // With WAL every finished file is on record even if the process is killed right after.
            Execute("PRAGMA journal_mode = WAL; PRAGMA synchronous = NORMAL;");
            Migrate();
        }
        catch
        {
            _connection.Dispose();
            throw;
        }
    }

    public static int SchemaVersion => Migrations.Length;

    public static string DefaultFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FileCaddie");

    public void Dispose()
    {
        lock (_lock)
        {
            _connection.Dispose();
        }
    }

    public IReadOnlyList<Basket> GetBaskets()
    {
        lock (_lock)
        {
            return Query(
                """
                SELECT id, name, created_at, (SELECT COUNT(*) FROM Item WHERE basket_id = Basket.id)
                FROM Basket ORDER BY id
                """,
                r => new Basket(r.GetInt64(0), r.GetString(1), Date(r.GetString(2)), r.GetInt32(3)));
        }
    }

    public Basket CreateBasket(string name)
    {
        lock (_lock)
        {
            name = CheckName(name, null);
            var now = DateTime.UtcNow;
            var id = Insert("INSERT INTO Basket (name, created_at) VALUES ($name, $now)", ("$name", name), ("$now", Text(now)));
            return new(id, name, now, 0);
        }
    }

    public void RenameBasket(long basketId, string name)
    {
        lock (_lock)
        {
            name = CheckName(name, basketId);
            Execute("UPDATE Basket SET name = $name WHERE id = $id", ("$name", name), ("$id", basketId));
        }
    }

    /// <summary>Forgets the basket and its list of paths. The files themselves are not touched.</summary>
    public void DeleteBasket(long basketId)
    {
        lock (_lock)
        {
            Execute("DELETE FROM Basket WHERE id = $id", ("$id", basketId));
        }
    }

    public IReadOnlyList<BasketItem> GetItems(long basketId)
    {
        lock (_lock)
        {
            return ReadItems("WHERE basket_id = $id", ("$id", basketId));
        }
    }

    public AddItemsResult AddItems(long basketId, IEnumerable<string> paths)
    {
        // Look at the disk before taking the lock; a slow network drive must not block others.
        var found = new List<(string Path, bool IsFolder, long? Size, DateTime Modified)>();
        var notFound = new List<string>();
        foreach (var path in paths)
        {
            if (Inspect(path) is { } item)
            {
                found.Add(item);
            }
            else
            {
                notFound.Add(path);
            }
        }

        lock (_lock)
        {
            using var transaction = _connection.BeginTransaction();
            // Compared here because SQLite only ignores case for ASCII letters.
            var known = ReadItems("WHERE basket_id = $id", ("$id", basketId))
                .Select(i => i.Path)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var added = 0;
            foreach (var item in found)
            {
                if (!known.Add(item.Path))
                {
                    continue;
                }

                Execute(
                    """
                    INSERT INTO Item (basket_id, path, is_folder, size, modified_at, added_at)
                    VALUES ($basket, $path, $folder, $size, $modified, $added)
                    """,
                    ("$basket", basketId), ("$path", item.Path), ("$folder", item.IsFolder), ("$size", item.Size),
                    ("$modified", Text(item.Modified)), ("$added", Text(DateTime.UtcNow)));
                added++;
            }

            transaction.Commit();
            return new(added, found.Count - added, notFound);
        }
    }

    /// <summary>Takes items off the list. The files themselves are not touched.</summary>
    public void RemoveItems(IEnumerable<long> itemIds)
    {
        lock (_lock)
        {
            using var transaction = _connection.BeginTransaction();
            foreach (var id in itemIds)
            {
                Execute("DELETE FROM Item WHERE id = $id", ("$id", id));
            }

            transaction.Commit();
        }
    }

    /// <summary>Compares each item with the disk. Can be slow for network drives.</summary>
    public IReadOnlyList<CheckedItem> CheckItems(long basketId) =>
        [.. GetItems(basketId).Select(item => new CheckedItem(item, Check(item)))];

    private static ItemState Check(BasketItem item) => Inspect(item.Path) switch
    {
        null => ItemState.Missing,
        { } now when now.IsFolder == item.IsFolder && now.Size == item.Size && now.Modified == item.ModifiedUtc => ItemState.Unchanged,
        _ => ItemState.Changed,
    };

    private static (string Path, bool IsFolder, long? Size, DateTime Modified)? Inspect(string path)
    {
        try
        {
            path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            var folder = new DirectoryInfo(path);
            if (folder.Exists)
            {
                return (path, true, null, folder.LastWriteTimeUtc);
            }

            var file = new FileInfo(path);
            return file.Exists ? (path, false, file.Length, file.LastWriteTimeUtc) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private string CheckName(string name, long? ownId)
    {
        name = name.Trim();
        ArgumentException.ThrowIfNullOrEmpty(name);
        var taken = Query("SELECT id, name FROM Basket", r => (Id: r.GetInt64(0), Name: r.GetString(1)))
            .Any(b => b.Id != ownId && string.Equals(b.Name, name, StringComparison.CurrentCultureIgnoreCase));
        return taken ? throw new BasketNameTakenException(name) : name;
    }

    private void Migrate()
    {
        var version = Query("PRAGMA user_version", r => r.GetInt32(0))[0];
        if (version > SchemaVersion)
        {
            throw new DatabaseTooNewException();
        }

        for (; version < SchemaVersion; version++)
        {
            using var transaction = _connection.BeginTransaction();
            Execute(Migrations[version]);
            Execute($"PRAGMA user_version = {version + 1}");
            transaction.Commit();
        }
    }

    private List<BasketItem> ReadItems(string where, params (string, object?)[] parameters) => Query(
        $"SELECT id, basket_id, path, is_folder, size, modified_at, added_at FROM Item {where} ORDER BY id",
        r => new BasketItem(
            r.GetInt64(0), r.GetInt64(1), r.GetString(2), r.GetBoolean(3), r.IsDBNull(4) ? null : r.GetInt64(4),
            Date(r.GetString(5)), Date(r.GetString(6))),
        parameters);

    private List<T> Query<T>(string sql, Func<SqliteDataReader, T> read, params (string, object?)[] parameters)
    {
        using var command = Command(sql, parameters);
        using var reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read())
        {
            rows.Add(read(reader));
        }

        return rows;
    }

    private void Execute(string sql, params (string, object?)[] parameters)
    {
        using var command = Command(sql, parameters);
        command.ExecuteNonQuery();
    }

    private long Insert(string sql, params (string, object?)[] parameters)
    {
        using var command = Command(sql + " RETURNING id", parameters);
        return (long)command.ExecuteScalar()!;
    }

    private SqliteCommand Command(string sql, (string Name, object? Value)[] parameters)
    {
        var command = _connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return command;
    }

    private static string Text(DateTime utc) => utc.ToString("O", CultureInfo.InvariantCulture);

    private static DateTime Date(string text) =>
        DateTime.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
}
