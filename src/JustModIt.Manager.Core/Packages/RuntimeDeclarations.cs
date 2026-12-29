using JustModIt.Manager.Core.Games;

namespace JustModIt.Manager.Core.Packages;

/// <summary>Checks the files a manifest declares against its operations.</summary>
internal static class RuntimeDeclarations
{
    /// <summary>The files a manifest declares as they lie on a game, each once and none of them patched or read by a module.</summary>
    /// <param name="manifest">The manifest as read.</param>
    /// <param name="game">The game it opens for; null for the manifest as written.</param>
    /// <exception cref="InvalidPackageException">A file is declared twice, patched or read by a module.</exception>
    public static IReadOnlyList<RuntimeFile> From(PackageManifest manifest, GameKey? game)
    {
        var folders = manifest.FoldersOn(game);
        List<RuntimeFile> files = [.. (manifest.RuntimeFiles ?? []).Select(file => file with { Path = FolderRename.Map(folders, file.Path) })];
        // A patch and a module need the store's content, which the software replaces.
        var originals = manifest.Operations.OfType<PatchOperation>().Select(patch => patch.Path)
            .Concat(manifest.Operations.OfType<CustomOperation>().SelectMany(custom => custom.Inputs.Values))
            .Select(path => FolderRename.Map(folders, path)).ToHashSet(PackagePath.Comparer);
        var declared = new HashSet<string>(PackagePath.Comparer);
        foreach (var file in files)
        {
            if (!declared.Add(file.Path) || originals.Contains(file.Path))
            {
                throw new InvalidPackageException(PackageError.InvalidManifest, file.Path);
            }
        }

        return files;
    }

    /// <summary>The folders a manifest declares as they lie on a game, each once.</summary>
    /// <param name="manifest">The manifest as read.</param>
    /// <param name="game">The game it opens for; null for the manifest as written.</param>
    /// <exception cref="InvalidPackageException">A folder is declared twice.</exception>
    public static IReadOnlyList<string> FoldersFrom(PackageManifest manifest, GameKey? game)
    {
        var rules = manifest.FoldersOn(game);
        List<string> folders = [.. (manifest.RuntimeFolders ?? []).Select(folder => FolderRename.Map(rules, folder.Path))];
        var declared = new HashSet<string>(PackagePath.Comparer);
        foreach (var folder in folders.Where(folder => !declared.Add(folder)))
        {
            throw new InvalidPackageException(PackageError.InvalidManifest, folder);
        }

        return folders;
    }
}
