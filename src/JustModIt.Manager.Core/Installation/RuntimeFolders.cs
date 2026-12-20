using JustModIt.Manager.Core.Packages;

namespace JustModIt.Manager.Core.Installation;

/// <summary>What the folders a package's software fills hold when the install is undone.</summary>
internal static class RuntimeFolders
{
    // A link is never followed, so nothing outside the folder goes with it; what it points to stays, and so does the link.
    private static readonly EnumerationOptions Contents = new()
    {
        RecurseSubdirectories = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
        IgnoreInaccessible = false,
    };

    /// <summary>
    /// The install's files with what its declared folders that the game lacked before hold now: each file as a declared file
    /// the game did not have, which the uninstall removes whatever it holds, and each folder as one the install created,
    /// which it removes once empty.
    /// </summary>
    /// <param name="files">The install's file list.</param>
    /// <param name="game">The game's folder.</param>
    public static InstalledFiles Expand(InstalledFiles files, GameFolder game)
    {
        if (files.RuntimeDirectories is not { Count: > 0 } declared)
        {
            return files;
        }

        var listed = files.Files.Select(file => file.Path).ToHashSet(PackagePath.Comparer);
        var found = new List<InstalledFile>();
        var folders = new List<string>();
        foreach (var folder in declared)
        {
            if (game.TryResolve(folder) is not { } path || !Directory.Exists(path)
                || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            {
                continue;
            }

            folders.Add(game.RelativePathOf(path));
            foreach (var entry in new DirectoryInfo(path).EnumerateFileSystemInfos("*", Contents))
            {
                var relative = game.RelativePathOf(entry.FullName);
                if (entry is DirectoryInfo)
                {
                    folders.Add(relative);
                }
                else if (listed.Add(relative))
                {
                    found.Add(new InstalledFile(relative, FileChange.Unchanged) { Runtime = true });
                }
            }
        }

        return files with
        {
            Files = [.. files.Files, .. found],
            CreatedDirectories =
            [
                .. files.CreatedDirectories.Concat(folders.OrderBy(folder => folder.Count(letter => letter == PackagePath.Separator)))
                    .Distinct(PackagePath.Comparer),
            ],
        };
    }
}
