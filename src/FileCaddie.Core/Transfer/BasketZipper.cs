using System.IO.Compression;
using System.Security.Cryptography;

namespace FileCaddie.Core.Transfer;

/// <param name="Name">Path inside the archive, with backslashes.</param>
public sealed record ZipItem(string Source, string Name, long Size, DateTime ModifiedUtc);

public sealed record ZipPlan(IReadOnlyList<ZipItem> Files, IReadOnlyList<string> EmptyFolders, IReadOnlyList<PlanProblem> Problems);

/// <summary>
/// Writes files into one zip archive. As with a transfer, the archive only appears under its own
/// name once it is complete and every file in it has been verified.
/// </summary>
public class BasketZipper(FileOperations? operations = null)
{
    private readonly FileOperations _operations = operations ?? new FileOperations();

    /// <summary>Lists what goes into the archive. A name that is used twice gets a number, as in a transfer.</summary>
    public static ZipPlan Plan(IEnumerable<string> sources, CancellationToken ct = default)
    {
        var scan = SourceScanner.Scan(sources, ct);
        var folders = scan.Folders.Select(f => f.RelativePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var wanted = scan.Files.Select(f => f.RelativePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = new List<ZipItem>(scan.Files.Count);
        foreach (var file in scan.Files)
        {
            var name = file.RelativePath;
            if (used.Contains(name) || folders.Contains(name))
            {
                name = Names.NextFree(name, n => used.Contains(n) || wanted.Contains(n) || folders.Contains(n));
            }

            used.Add(name);
            files.Add(new(file.Path, name, file.Size, file.ModifiedUtc));
        }

        var parents = files.Select(f => f.Name).Concat(folders)
            .Select(Path.GetDirectoryName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return new(files, [.. folders.Where(f => !parents.Contains(f))], scan.Problems);
    }

    public TransferReport Write(ZipPlan plan, string archivePath, bool replace, TransferOptions options, CancellationToken ct)
    {
        archivePath = Path.GetFullPath(archivePath);
        var temporary = Path.Combine(
            Path.GetDirectoryName(archivePath)!, TransferEngine.TemporaryFilePrefix(options.RunTag) + "zip.tmp");
        var results = new FileResult?[plan.Files.Count];
        var status = FileStatus.Failed;
        var reason = Reason.None;
        string? detail = null;
        try
        {
            if (plan.Files.Any(f => string.Equals(f.Source, archivePath, StringComparison.OrdinalIgnoreCase)))
            {
                // Replacing an archive that is itself in the basket would destroy it.
                throw new TransferException(Reason.DestinationExists);
            }

            // A file that breaks off halfway leaves a damaged entry, so the archive is started again without it.
            while (!TryWrite(plan, temporary, results, options.Progress, ct))
            {
            }

            if (plan.EmptyFolders.Count > 0 || Array.Exists(results, r => r!.Status == FileStatus.Zipped))
            {
                Verify(plan, temporary, results, options.Progress, ct);
                ct.ThrowIfCancellationRequested();
                _operations.Rename(temporary, archivePath, replace);
            }
        }
        catch (OperationCanceledException)
        {
            (status, reason) = (FileStatus.Cancelled, Reason.Cancelled);
        }
        catch (Exception ex)
        {
            (reason, detail) = (Errors.ToReason(ex, Reason.DestinationUnavailable), ex.Message);
        }

        TryDelete(temporary);

        var all = plan.Problems
            .Select(p => new FileResult(p.Source, null, p.Status) { Reason = p.Reason, Detail = p.Detail })
            .Concat(plan.Files.Select((file, i) =>
            {
                // Without an archive nothing was zipped, but files that failed by themselves keep their own reason.
                var result = results[i] is { } own && (reason == Reason.None || own.Status == FileStatus.Failed)
                    ? own
                    : new FileResult(file.Source, null, status) { Reason = reason, Detail = detail };
                return result with { Index = i, Destination = Path.Combine(archivePath, file.Name), Size = file.Size, ModifiedUtc = file.ModifiedUtc };
            }))
            .ToList();
        all.ForEach(r => options.OnResult?.Invoke(r));
        return new(all, status == FileStatus.Cancelled);
    }

    /// <returns>False when a file broke off halfway. It is then marked as failed and left out next time.</returns>
    private bool TryWrite(ZipPlan plan, string temporary, FileResult?[] results, IProgress<TransferProgress>? progress, CancellationToken ct)
    {
        var meter = new Meter(plan, progress, 0);
        using var output = new FileStream(temporary, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        using var archive = new ZipArchive(output, ZipArchiveMode.Create);
        foreach (var folder in plan.EmptyFolders)
        {
            archive.CreateEntry(EntryName(folder) + "/");
        }

        var buffer = new byte[1024 * 1024];
        for (var i = 0; i < plan.Files.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var file = plan.Files[i];
            meter.Start(i);
            if (results[i]?.Status == FileStatus.Failed)
            {
                continue;
            }

            FileStream source;
            try
            {
                source = _operations.OpenSource(file.Source);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                results[i] = Failed(file, ex);
                continue;
            }

            using (source)
            {
                var entry = archive.CreateEntry(EntryName(file.Name));
                entry.LastWriteTime = ZipDate(file.ModifiedUtc);
                using var target = entry.Open();
                using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    int read;
                    try
                    {
                        read = ReadSource(source, buffer);
                    }
                    catch (IOException ex)
                    {
                        results[i] = Failed(file, ex);
                        return false;
                    }

                    if (read == 0)
                    {
                        break;
                    }

                    sha.AppendData(buffer, 0, read);
                    target.Write(buffer, 0, read);
                    meter.Advance(read);
                }

                results[i] = new(file.Source, null, FileStatus.Zipped) { Hash = Convert.ToHexStringLower(sha.GetHashAndReset()) };
            }
        }

        return true;
    }

    /// <summary>Lets tests make reading fail halfway through a file.</summary>
    internal virtual int ReadSource(FileStream source, byte[] buffer) => source.Read(buffer);

    private void Verify(ZipPlan plan, string temporary, FileResult?[] results, IProgress<TransferProgress>? progress, CancellationToken ct)
    {
        var meter = new Meter(plan, progress, 1);
        using var archive = ZipFile.OpenRead(temporary);
        var entries = archive.Entries.Skip(plan.EmptyFolders.Count).GetEnumerator();
        for (var i = 0; i < plan.Files.Count; i++)
        {
            meter.Start(i);
            if (results[i]!.Status != FileStatus.Zipped)
            {
                continue;
            }

            entries.MoveNext();
            using var content = entries.Current.Open();
            if (_operations.Hash(content, meter.AdvanceTo, ct) != results[i]!.Hash)
            {
                throw new TransferException(Reason.VerifyFailed);
            }
        }
    }

    private static FileResult Failed(ZipItem file, Exception ex) => new(file.Source, null, FileStatus.Failed)
    {
        Reason = Errors.ToReason(ex, Reason.SourceMissing),
        Detail = ex.Message,
    };

    private void TryDelete(string temporary)
    {
        try
        {
            if (File.Exists(temporary))
            {
                _operations.Delete(temporary);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The drive is gone or the file is held open, for example by a virus scanner.
        }
    }

    private static string EntryName(string path) => path.Replace('\\', '/');

    /// <summary>Zip archives store local time and only support the years 1980 to 2107.</summary>
    private static DateTimeOffset ZipDate(DateTime utc)
    {
        var local = new DateTimeOffset(utc).ToLocalTime();
        return local.Year is >= 1980 and <= 2107 ? local : new DateTimeOffset(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
    }

    /// <summary>Progress over two passes: writing and verifying each count for half.</summary>
    private sealed class Meter(ZipPlan plan, IProgress<TransferProgress>? progress, int pass)
    {
        private readonly long _total = plan.Files.Sum(f => f.Size);
        private long _finished;
        private long _current;
        private int _index = -1;
        private long _lastReport;

        public void Start(int index)
        {
            if (_index >= 0)
            {
                _finished += plan.Files[_index].Size;
            }

            (_index, _current) = (index, 0);
            Report();
        }

        public void Advance(long bytes) => AdvanceTo(_current + bytes);

        public void AdvanceTo(long bytes)
        {
            _current = bytes;
            Report();
        }

        private void Report()
        {
            if (progress is null || Environment.TickCount64 - _lastReport < 50)
            {
                return;
            }

            _lastReport = Environment.TickCount64;
            var bytes = (pass * _total + _finished + Math.Min(_current, plan.Files[_index].Size)) / 2;
            var files = (pass * plan.Files.Count + _index) / 2;
            progress.Report(new(files, plan.Files.Count, bytes, _total, plan.Files[_index].Source));
        }
    }
}
