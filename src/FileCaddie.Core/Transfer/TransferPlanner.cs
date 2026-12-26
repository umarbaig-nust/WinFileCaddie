namespace FileCaddie.Core.Transfer;

/// <summary>Works out what a transfer would do, without changing anything on disk.</summary>
public sealed class TransferPlanner(FileOperations? operations = null)
{
    private readonly FileOperations _operations = operations ?? new FileOperations();

    public TransferPlan Plan(
        IEnumerable<string> sources,
        string destinationFolder,
        TransferMode mode,
        CancellationToken ct = default)
    {
        var destination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destinationFolder));
        var realDestination = FileOperations.RealPath(destination);
        var problems = new List<PlanProblem>();

        var accepted = sources.Where(source =>
        {
            var reason = RejectFolder(source, realDestination);
            if (reason == Reason.None)
            {
                return true;
            }

            problems.Add(new(source, reason == Reason.AlreadyThere ? FileStatus.Skipped : FileStatus.Failed, reason));
            return false;
        }).ToList();

        var scan = SourceScanner.Scan(accepted, ct);
        problems.AddRange(scan.Problems);

        var folders = new List<PlannedFolder>();
        var folderDestinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var blockedFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in scan.Folders)
        {
            var target = Path.Combine(destination, folder.RelativePath);
            if (blockedFolders.Contains(Path.GetDirectoryName(target)!) || File.Exists(target))
            {
                blockedFolders.Add(target);
                problems.Add(new(folder.Path, FileStatus.Failed, Reason.DestinationIsFile, target));
                continue;
            }

            folderDestinations.Add(target);
            folders.Add(new(folder.Path, target));
        }

        var sourcePaths = scan.Files.Select(f => f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var fileDestinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = new List<PlannedFile>();
        var sameVolume = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        long bytesToWrite = 0;
        foreach (var file in scan.Files)
        {
            ct.ThrowIfCancellationRequested();
            var target = Path.Combine(destination, file.RelativePath);
            if (blockedFolders.Contains(Path.GetDirectoryName(target)!))
            {
                problems.Add(new(file.Path, FileStatus.Failed, Reason.DestinationIsFile, target));
                continue;
            }

            var conflict = FindConflict(file.Path, target, fileDestinations, folderDestinations, sourcePaths);
            if (conflict == ConflictKind.SameFile && mode == TransferMode.Move)
            {
                problems.Add(new(file.Path, FileStatus.Skipped, Reason.AlreadyThere));
                continue;
            }

            fileDestinations.Add(target);
            files.Add(new(files.Count, file.Path, target, file.Size, file.ModifiedUtc, conflict));

            if (!sameVolume.TryGetValue(file.Item, out var same))
            {
                sameVolume[file.Item] = same = _operations.IsSameVolume(file.Item, destination);
            }

            if (mode == TransferMode.Copy || !same)
            {
                bytesToWrite += file.Size;
            }
        }

        return new(mode, destination, files, folders, problems, bytesToWrite, _operations.FreeSpace(destination));
    }

    private static Reason RejectFolder(string source, string realDestination)
    {
        if (!Directory.Exists(source))
        {
            return Reason.None;
        }

        var real = Path.TrimEndingDirectorySeparator(FileOperations.RealPath(source));
        if (IsSameOrInside(realDestination, real))
        {
            return Reason.DestinationInsideSource;
        }

        var parent = Path.GetDirectoryName(real);
        return parent is not null && string.Equals(
            Path.TrimEndingDirectorySeparator(parent),
            Path.TrimEndingDirectorySeparator(realDestination),
            StringComparison.OrdinalIgnoreCase)
            ? Reason.AlreadyThere
            : Reason.None;
    }

    private static bool IsSameOrInside(string path, string folder)
    {
        path = Path.TrimEndingDirectorySeparator(path);
        return string.Equals(path, folder, StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith(Path.EndsInDirectorySeparator(folder) ? folder : folder + '\\', StringComparison.OrdinalIgnoreCase);
    }

    private static ConflictKind FindConflict(
        string source,
        string target,
        HashSet<string> fileDestinations,
        HashSet<string> folderDestinations,
        HashSet<string> sourcePaths)
    {
        if (File.Exists(target) && FileOperations.IsSameFile(source, target))
        {
            return ConflictKind.SameFile;
        }

        // A target that is itself being transferred must not be replaced either.
        if (fileDestinations.Contains(target) || folderDestinations.Contains(target) || sourcePaths.Contains(target))
        {
            return ConflictKind.DuplicateName;
        }

        return File.Exists(target) ? ConflictKind.ExistingFile
            : Directory.Exists(target) ? ConflictKind.ExistingFolder
            : ConflictKind.None;
    }
}
