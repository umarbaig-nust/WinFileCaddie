namespace FileCaddie.Core.Transfer;

public static class ConflictResolver
{
    /// <summary>
    /// Applies one choice per conflict. Where replacing would lose data (see
    /// <see cref="PlannedFile.CanReplace"/>) the file is renamed instead.
    /// </summary>
    public static ResolvedTransfer Resolve(TransferPlan plan, Func<PlannedFile, ConflictChoice> choose)
    {
        // New names must avoid every planned name, including those of files later in the list.
        var taken = plan.Files.Select(f => f.Destination)
            .Concat(plan.Folders.Select(f => f.Destination))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var files = new List<ResolvedFile>(plan.Files.Count);
        foreach (var file in plan.Files)
        {
            if (file.Conflict == ConflictKind.None)
            {
                files.Add(new(file, null, file.Destination));
                continue;
            }

            var choice = choose(file);
            if (choice == ConflictChoice.Replace && !file.CanReplace)
            {
                choice = ConflictChoice.Rename;
            }

            var destination = file.Destination;
            if (choice == ConflictChoice.Rename)
            {
                destination = Names.NextFree(destination, path => taken.Contains(path) || Path.Exists(path));
                taken.Add(destination);
            }

            files.Add(new(file, choice, destination));
        }

        return new(plan.Mode, files, plan.Folders, plan.Problems);
    }
}
