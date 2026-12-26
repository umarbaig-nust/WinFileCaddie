using System.Diagnostics;

namespace FileCaddie.Core.Transfer;

public sealed record TransferOptions
{
    /// <summary>Marks this run's temporary files, so they can be found again if the run is killed.</summary>
    public string RunTag { get; init; } = Guid.NewGuid().ToString("N");

    public IProgress<TransferProgress>? Progress { get; init; }

    /// <summary>Called as soon as each result is final.</summary>
    public Action<FileResult>? OnResult { get; init; }
}

/// <summary>
/// Carries out a resolved transfer. A file only appears at its destination once it is complete and
/// verified, and an original is only deleted after that.
/// </summary>
public sealed class TransferEngine(FileOperations? operations = null)
{
    private readonly FileOperations _operations = operations ?? new FileOperations();

    public static string TemporaryFilePrefix(string runTag) => $"~filecaddie-{runTag}-";

    public TransferReport Run(ResolvedTransfer transfer, TransferOptions options, CancellationToken ct) =>
        new Execution(_operations, transfer, options, ct).Run();

    private sealed class Execution(
        FileOperations operations,
        ResolvedTransfer transfer,
        TransferOptions options,
        CancellationToken ct)
    {
        private readonly List<FileResult> _results = [];
        private readonly Dictionary<string, PlannedFolder> _plannedFolders = PlannedByDestination(transfer.Folders);
        private readonly long _totalBytes = transfer.Files.Sum(f => f.File.Size);
        private readonly Stopwatch _sinceReport = Stopwatch.StartNew();
        private long _bytesDone;
        private int _filesDone;

        public TransferReport Run()
        {
            foreach (var problem in transfer.Problems)
            {
                Add(new(problem.Source, null, problem.Status) { Reason = problem.Reason, Detail = problem.Detail });
            }

            foreach (var file in transfer.Files)
            {
                Report(file, 0, force: _filesDone == 0);
                Add(Process(file) with { Index = file.File.Index });
                _filesDone++;
                _bytesDone += file.File.Size;
            }

            if (!ct.IsCancellationRequested)
            {
                CreateEmptyFolders();
            }

            if (transfer.Mode == TransferMode.Move)
            {
                RemoveEmptiedFolders();
            }

            Report(null, 0, force: true);
            return new(_results, ct.IsCancellationRequested && _results.Exists(r => r.Status == FileStatus.Cancelled));
        }

        private FileResult Process(ResolvedFile file)
        {
            var result = new FileResult(file.File.Source, file.Destination, FileStatus.Failed) { Size = file.File.Size };
            if (ct.IsCancellationRequested)
            {
                return result with { Status = FileStatus.Cancelled, Reason = Reason.Cancelled };
            }

            if (file.Choice == ConflictChoice.Skip)
            {
                return result with { Status = FileStatus.Skipped, Reason = Reason.ChosenSkip };
            }

            var notFound = Reason.SourceMissing;
            try
            {
                if (!File.Exists(file.File.Source))
                {
                    // Lets a permission problem surface as such instead of as a missing file.
                    File.GetAttributes(file.File.Source);
                    throw new TransferException(Reason.SourceMissing);
                }

                notFound = Reason.DestinationUnavailable;
                EnsureFolder(Path.GetDirectoryName(file.Destination)!);
                if (file.Choice == ConflictChoice.Replace && FileOperations.IsSameFile(file.File.Source, file.Destination))
                {
                    return result with { Status = FileStatus.Skipped, Reason = Reason.AlreadyThere };
                }

                return transfer.Mode == TransferMode.Move && TryRename(file) is { } destination
                    ? Finished(result, FileStatus.Moved, destination)
                    : CopyVerified(file, result);
            }
            catch (OperationCanceledException)
            {
                return result with { Status = FileStatus.Cancelled, Reason = Reason.Cancelled };
            }
            catch (Exception ex)
            {
                // One bad file must never stop the others.
                return result with { Reason = Errors.ToReason(ex, notFound), Detail = ex.Message };
            }
        }

        /// <summary>Moves by renaming. Returns null when source and destination are on different drives.</summary>
        private string? TryRename(ResolvedFile file)
        {
            try
            {
                return Commit(file.File.Source, file);
            }
            catch (IOException ex) when (Errors.Code(ex) == Errors.NotSameDevice)
            {
                return null;
            }
        }

        private FileResult CopyVerified(ResolvedFile file, FileResult result)
        {
            var source = file.File.Source;
            var temporary = Path.Combine(
                Path.GetDirectoryName(file.Destination)!,
                $"{TemporaryFilePrefix(options.RunTag)}{file.File.Index}.tmp");

            // Stays open until the end, so the source cannot change between copying and deleting.
            using var locked = operations.OpenSource(source);
            string destination, hash;
            var committed = false;
            try
            {
                // Copying and verifying each count for half of the file's progress.
                var size = Math.Max(1, locked.Length);
                operations.Copy(source, temporary, bytes => Report(file, 0.5 * bytes / size), ct);
                if (transfer.Mode == TransferMode.Move)
                {
                    operations.Flush(temporary);
                }

                hash = operations.Hash(locked, bytes => Report(file, 0.5 + 0.25 * bytes / size), ct);
                if (operations.HashFile(temporary, bytes => Report(file, 0.75 + 0.25 * bytes / size), ct) != hash)
                {
                    throw new TransferException(Reason.VerifyFailed);
                }

                ct.ThrowIfCancellationRequested();
                destination = Commit(temporary, file);
                committed = true;
            }
            finally
            {
                if (!committed)
                {
                    TryDelete(temporary);
                }
            }

            result = Finished(result, FileStatus.Copied, destination) with { Hash = hash };
            if (transfer.Mode == TransferMode.Copy)
            {
                return result;
            }

            // No cancelling from here: the copy is in place, so finish the move.
            try
            {
                if (!FileOperations.IsSameFile(locked.SafeFileHandle, source))
                {
                    return result with { Status = FileStatus.OriginalKept, Reason = Reason.OriginalNotDeleted };
                }

                operations.Delete(source);
                return result with { Status = FileStatus.Moved };
            }
            catch (Exception ex)
            {
                return result with { Status = FileStatus.OriginalKept, Reason = Reason.OriginalNotDeleted, Detail = ex.Message };
            }
        }

        /// <summary>Renames into place. Only a chosen "replace" may overwrite; "rename" tries further names.</summary>
        private string Commit(string from, ResolvedFile file)
        {
            var destination = file.Destination;
            while (true)
            {
                try
                {
                    operations.Rename(from, destination, file.Choice == ConflictChoice.Replace);
                    return destination;
                }
                catch (IOException ex) when (file.Choice == ConflictChoice.Rename && Errors.IsAlreadyExists(ex))
                {
                    var planned = transfer.Files.Select(f => f.Destination).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    destination = Names.NextFree(file.File.Destination, path => planned.Contains(path) || Path.Exists(path));
                }
            }
        }

        private static FileResult Finished(FileResult result, FileStatus status, string destination)
        {
            result = result with { Status = status, Destination = destination };
            try
            {
                // Recorded as the destination drive stores them, for the "unchanged" check of undo.
                var info = new FileInfo(destination);
                return result with { Size = info.Length, ModifiedUtc = info.LastWriteTimeUtc };
            }
            catch (IOException)
            {
                return result;
            }
        }

        private void EnsureFolder(string folder)
        {
            if (Directory.Exists(folder))
            {
                return;
            }

            if (Path.GetDirectoryName(folder) is { } parent)
            {
                EnsureFolder(parent);
            }

            Directory.CreateDirectory(folder);
            if (_plannedFolders.TryGetValue(folder, out var planned))
            {
                Add(new(planned.Source, folder, FileStatus.FolderCreated));
            }
        }

        private void CreateEmptyFolders()
        {
            foreach (var folder in transfer.Folders)
            {
                try
                {
                    EnsureFolder(folder.Destination);
                }
                catch (Exception ex)
                {
                    Add(new(folder.Source, folder.Destination, FileStatus.Failed)
                    {
                        Reason = Errors.ToReason(ex, Reason.DestinationUnavailable),
                        Detail = ex.Message,
                    });
                }
            }
        }

        /// <summary>
        /// Deletes source folders that the move left empty. Anything still inside, such as a skipped
        /// file or one added meanwhile, keeps its folder.
        /// </summary>
        private void RemoveEmptiedFolders()
        {
            foreach (var folder in transfer.Folders.Reverse())
            {
                try
                {
                    if (!Directory.Exists(folder.Destination) || Directory.EnumerateFileSystemEntries(folder.Source).Any())
                    {
                        continue;
                    }

                    var info = new DirectoryInfo(folder.Source);
                    if (info.Attributes.HasFlag(FileAttributes.ReadOnly))
                    {
                        info.Attributes &= ~FileAttributes.ReadOnly;
                    }

                    info.Delete(recursive: false);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // An empty folder left behind loses nothing.
                }
            }
        }

        private void TryDelete(string temporary)
        {
            try
            {
                if (File.Exists(temporary))
                {
                    operations.Delete(temporary);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The drive is gone or the file is held open, for example by a virus scanner.
            }
        }

        private void Add(FileResult result)
        {
            _results.Add(result);
            options.OnResult?.Invoke(result);
        }

        private void Report(ResolvedFile? file, double fraction, bool force = false)
        {
            if (options.Progress is null || (!force && _sinceReport.ElapsedMilliseconds < 50))
            {
                return;
            }

            _sinceReport.Restart();
            var current = file is null ? 0 : (long)(file.File.Size * Math.Min(1, fraction));
            options.Progress.Report(new(_filesDone, transfer.Files.Count, _bytesDone + current, _totalBytes, file?.File.Source));
        }

        private static Dictionary<string, PlannedFolder> PlannedByDestination(IEnumerable<PlannedFolder> folders)
        {
            // Two folders with one name merge into one destination; the first one stands for it.
            var result = new Dictionary<string, PlannedFolder>(StringComparer.OrdinalIgnoreCase);
            foreach (var folder in folders)
            {
                result.TryAdd(folder.Destination, folder);
            }

            return result;
        }
    }
}
