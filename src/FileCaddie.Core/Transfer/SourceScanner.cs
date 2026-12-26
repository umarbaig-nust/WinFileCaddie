namespace FileCaddie.Core.Transfer;

/// <param name="Item">The basket item this came from.</param>
/// <param name="RelativePath">Where it goes below the destination, such as "docs\a.txt".</param>
public sealed record ScannedFile(string Item, string Path, string RelativePath, long Size, DateTime ModifiedUtc);

public sealed record ScannedFolder(string Item, string Path, string RelativePath);

public sealed record ScanResult(
    IReadOnlyList<ScannedFile> Files,
    IReadOnlyList<ScannedFolder> Folders,
    IReadOnlyList<PlanProblem> Problems);

/// <summary>Lists every file below a set of sources. Reads only; folders come before their contents.</summary>
public static class SourceScanner
{
    private static readonly EnumerationOptions Everything = new()
    {
        AttributesToSkip = 0,
        IgnoreInaccessible = false,
    };

    public static ScanResult Scan(IEnumerable<string> sources, CancellationToken ct)
    {
        var files = new List<ScannedFile>();
        var folders = new List<ScannedFolder>();
        var problems = new List<PlanProblem>();

        foreach (var item in WithoutNested(sources, problems))
        {
            ct.ThrowIfCancellationRequested();
            var name = Path.GetFileName(item);
            if (name.Length == 0)
            {
                // A whole drive has no name to give the copy.
                problems.Add(new(item, FileStatus.Failed, Reason.NameNotSupported));
                continue;
            }

            try
            {
                FileSystemInfo info = Directory.Exists(item) ? new DirectoryInfo(item) : new FileInfo(item);
                if (!info.Exists)
                {
                    problems.Add(new(item, FileStatus.Failed, Reason.SourceMissing));
                    continue;
                }

                Walk(item, info, files, folders, problems, ct);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                problems.Add(Problem(item, ex));
            }
        }

        return new(files, folders, problems);
    }

    /// <summary>Removes duplicates and items that sit inside another item, which already covers them.</summary>
    private static List<string> WithoutNested(IEnumerable<string> sources, List<PlanProblem> problems)
    {
        var all = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in sources)
        {
            var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
            if (seen.Add(path))
            {
                all.Add(path);
            }
        }

        return all.FindAll(path =>
        {
            for (var parent = Path.GetDirectoryName(path); parent is not null; parent = Path.GetDirectoryName(parent))
            {
                if (seen.Contains(parent) && Path.GetFileName(parent).Length > 0)
                {
                    problems.Add(new(path, FileStatus.Skipped, Reason.IncludedInFolder, parent));
                    return false;
                }
            }

            return true;
        });
    }

    private static void Walk(
        string item,
        FileSystemInfo root,
        List<ScannedFile> files,
        List<ScannedFolder> folders,
        List<PlanProblem> problems,
        CancellationToken ct)
    {
        var pending = new Stack<(FileSystemInfo Info, string RelativePath)>();
        pending.Push((root, root.Name));
        while (pending.TryPop(out var next))
        {
            ct.ThrowIfCancellationRequested();
            var (info, relativePath) = next;
            try
            {
                if (info.Attributes.HasFlag(FileAttributes.ReparsePoint) && info.LinkTarget is not null)
                {
                    // Following a link could loop forever, or move files the user did not pick.
                    problems.Add(new(info.FullName, FileStatus.Skipped, Reason.LinkNotFollowed));
                    continue;
                }

                if (info is FileInfo file)
                {
                    files.Add(new(item, file.FullName, relativePath, file.Length, file.LastWriteTimeUtc));
                    continue;
                }

                folders.Add(new(item, info.FullName, relativePath));
                foreach (var child in ((DirectoryInfo)info).EnumerateFileSystemInfos("*", Everything).Reverse())
                {
                    if (child.Name[^1] is ' ' or '.')
                    {
                        // Windows drops the last character of such names and would open a different file.
                        problems.Add(new(info.FullName + '\\' + child.Name, FileStatus.Failed, Reason.NameNotSupported));
                        continue;
                    }

                    pending.Push((child, Path.Combine(relativePath, child.Name)));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                problems.Add(Problem(info.FullName, ex));
            }
        }
    }

    private static PlanProblem Problem(string path, Exception ex) =>
        new(path, FileStatus.Failed, Errors.ToReason(ex, Reason.SourceMissing), ex.Message);
}
