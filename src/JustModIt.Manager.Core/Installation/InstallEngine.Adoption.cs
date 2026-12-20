using JustModIt.Manager.Core.Games;
using JustModIt.Manager.Core.IO;
using JustModIt.Manager.Core.Packages;
using JustModIt.Manager.Core.Settings;

namespace JustModIt.Manager.Core.Installation;

public sealed partial class InstallEngine
{
    public Task<InstallRecord?> AdoptMovedAsync(Guid recordId, InstalledGame game, IProgress<InstallProgress>? progress,
        CancellationToken cancellationToken)
    {
        return EnqueueAsync(() => AdoptCoreAsync(recordId, game, progress, cancellationToken), cancellationToken);
    }

    private async Task<InstallRecord?> AdoptCoreAsync(Guid recordId, InstalledGame game, IProgress<InstallProgress>? progress,
        CancellationToken cancellationToken)
    {
        if (_store.FolderOf(recordId).HasJournal)
        {
            throw new InstallBlockedException([new RecoveryPendingIssue(recordId)]);
        }

        var (record, files) = await LoadAsync(recordId, cancellationToken).ConfigureAwait(false);
        var target = OpenGame(game.InstallDirectory);
        if (PathComparison.AreSame(target.Root, record.InstallDirectory))
        {
            return record;
        }

        ThrowIfAny(PendingOn(target.Root));
        // The player may have installed into the new folder meanwhile, backing this install's files up as originals; two
        // installs must never own one file.
        var unreadable = new List<InstallIssue>();
        var owners = await OwnersAsync(await _store.LoadAllAsync(cancellationToken).ConfigureAwait(false), target.Root, recordId,
            unreadable, cancellationToken).ConfigureAwait(false);
        var folders = (files.RuntimeDirectories ?? []).Select(folder => PackagePath.ToFullPath(target.Root, folder)).ToList();
        if (unreadable.Count > 0 || files.Files.Any(file => owners.Files.ContainsKey(PackagePath.ToFullPath(target.Root, file.Path)))
            || owners.Files.Keys.Concat(owners.Folders.Keys).Any(owned => folders.Exists(folder => PathComparison.Overlaps(folder, owned))))
        {
            return null;
        }

        using var gameLock = Lock(target);
        var tracker = new ProgressTracker(progress, InstallStage.Verifying, FileInspector.Checked(files).Count(),
            FileInspector.BytesToHash(files));
        var inspected = await FileInspector.InspectAllAsync(files, target, tracker, cancellationToken).ConfigureAwait(false);
        if (!IsThere(inspected, files, target))
        {
            return null;
        }

        var backup = record.Backup;
        if (backup.Location == BackupLocation.GameFolder)
        {
            // The store moved the hidden folder together with the game.
            var moved = BackupFolders.For(BackupChoice.GameFolder, target.Root, record.Game, recordId, _options)!;
            if (Directory.Exists(moved.Directory) || !Directory.Exists(backup.Directory))
            {
                backup = moved;
            }
        }

        var adopted = record with { InstallDirectory = target.Root, GameVolume = _volumes.GetVolumeId(target.Root), Backup = backup };
        await _ownership.ClaimAsync(target.Root, cancellationToken).ConfigureAwait(false);
        _hook.Before(ChangeKind.Record);
        await _store.SaveRecordAsync(adopted, cancellationToken).ConfigureAwait(false);
        await LeaveAsync(record.InstallDirectory, recordId).ConfigureAwait(false);
        _logger.Adopted(recordId);
        return adopted;
    }

    // A file the install deleted being absent proves little on its own, so a file it wrote has to be there unless it only
    // deleted files. Files the package's software changes are never read; when the package wrote only such files, one of
    // them being there is enough.
    private static bool IsThere(List<InspectedFile> inspected, InstalledFiles files, GameFolder target)
    {
        var written = inspected.Where(file => file.File.Change != FileChange.Deleted).ToList();
        if (written.Count > 0)
        {
            return written.Any(file => file.Integrity == FileIntegrity.Intact);
        }

        var declared = files.Files.Where(file => file is { Runtime: true, Change: FileChange.Added or FileChange.Replaced }).ToList();
        return declared.Count > 0
            ? declared.Exists(file => target.TryResolve(file.Path) is { } path && File.Exists(path))
            : inspected.Count > 0 && inspected.All(file => file.Integrity == FileIntegrity.Intact);
    }
}
