namespace FileCaddie.Core.Transfer;

public static class Names
{
    private const int MaxNameLength = 255;

    /// <summary>
    /// Returns "name (2).ext", "name (3).ext" and so on, using the first one that is not taken.
    /// </summary>
    public static string NextFree(string path, Func<string, bool> isTaken)
    {
        var separator = path.LastIndexOfAny(['\\', '/']) + 1;
        var folder = path[..separator];
        var name = path[separator..];
        var extension = Path.GetExtension(name);
        var stem = name[..^extension.Length];
        if (stem.Length == 0)
        {
            // ".gitignore" has no stem; number the whole name.
            (stem, extension) = (extension, "");
        }

        for (var n = 2; ; n++)
        {
            var suffix = $" ({n}){extension}";
            var room = Math.Max(1, MaxNameLength - suffix.Length);
            var candidate = folder + (stem.Length > room ? stem[..room] : stem) + suffix;
            if (!isTaken(candidate))
            {
                return candidate;
            }
        }
    }
}
