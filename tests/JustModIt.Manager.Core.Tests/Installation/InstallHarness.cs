using System.Collections.Concurrent;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using JustModIt.Manager.Core.Collections;
using JustModIt.Manager.Core.CustomSteps;
using JustModIt.Manager.Core.Games;
using JustModIt.Manager.Core.Installation;
using JustModIt.Manager.Core.IO;
using JustModIt.Manager.Core.Library;
using JustModIt.Manager.Core.Packages;
using JustModIt.Manager.Core.Platform;
using JustModIt.Manager.Core.Safety;
using JustModIt.Manager.Core.Settings;
using JustModIt.Manager.Core.Tests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace JustModIt.Manager.Core.Tests.Installation;

/// <summary>A game folder, the app's data folder, a folder the player picked for backups and an engine over them.</summary>
internal sealed class InstallHarness : IAsyncDisposable
{
    public const string HiddenFolderName = ".example-app";
    public const string GameVolume = "VOLUME-GAMES";
    public const string OtherVolume = "VOLUME-OTHER";

    public static readonly byte[] OriginalPak = TestPatch.RandomBytes(256 << 10, seed: 1);
    public static readonly byte[] ChangedPak = Change(OriginalPak);

    public static readonly InstallSource Source = new()
    {
        ProjectId = "project-1",
        ProjectSlug = "example-project",
        ProjectName = "Example Project",
        GameSlug = "example-game",
        GameName = "Example Game",
        TeamSlug = "example-team",
        TeamName = "Example Team",
        ReleaseId = "release-1",
        ReleaseLabel = "v1.2",
        ReleaseVersion = 3,
        ReleaseFileId = "file-1",
        VariantName = "Text only",
        CoverUrl = new Uri("https://images.example.com/covers/example-game.jpg"),
        CoverPath = "cache/images/example-game.jpg",
    };

    private readonly TempDirectory _temp = new();
    private readonly List<InstallEngine> _engines = [];

    /// <summary>Creates the folders, the game's files and an engine that keeps backups in the game folder.</summary>
    /// <param name="slowBackupCopyBytes">From how many bytes copying originals to another drive is worth a warning.</param>
    public InstallHarness(long slowBackupCopyBytes = 1L << 30)
    {
        var root = PathCanonicalizer.Canonicalize(_temp.Path);
        GameRoot = Directory.CreateDirectory(Path.Join(root, "Game")).FullName;
        AppData = Path.Join(root, "AppData");
        OtherAppData = Path.Join(root, "OtherAppData");
        CustomFolder = Directory.CreateDirectory(Path.Join(root, "Backups")).FullName;
        Packages = Path.Join(root, "Packages");
        Crashes = Path.Join(root, "Crashes");
        Results = new StepResults(Path.Join(root, "Cache", "steps"), TimeProvider.System);
        SlowBackupCopyBytes = slowBackupCopyBytes;
        Volumes.Assign(root, GameVolume);
        Probe.InstallDirectory = GameRoot;
        Engine = CreateEngine();

        WriteGameFile("bin/game.exe", TestPatch.RandomBytes(64 << 10, seed: 2));
        WriteGameFile("bin/library.dll", "original library");
        WriteGameFile("data/strings.pak", OriginalPak);
        WriteGameFile("movies/intro.bik", "video");
        WriteGameFile("readme.txt", "Read me");
    }

    public string GameRoot { get; }

    public string AppData { get; }

    /// <summary>The data folder of another app installed next to this one.</summary>
    public string OtherAppData { get; }

    public string CustomFolder { get; }

    public string Packages { get; }

    public string Crashes { get; }

    /// <summary>The files that custom steps made, in a folder of its own beside the app's data.</summary>
    public StepResults Results { get; }

    public PackageReader Reader { get; } = new() { Supported = TestPackage.SupportedWithSteps };

    public BackupChoice Backup { get; set; } = BackupChoice.GameFolder;

    public FakeVolumes Volumes { get; } = new();

    public FakeTimeProvider Time { get; } = new(TestProjects.Now);

    public FakeGameProbe Probe { get; } = new();

    public FakeLockHolders LockHolders { get; } = new();

    public InstallEngine Engine { get; }

    public Action<ChangeKind, string?>? BeforeChange { get; set; }

    public long SlowBackupCopyBytes { get; }

    public InstalledGame Game => new()
    {
        Key = TestProjects.Game,
        Name = "Example Game",
        InstallDirectory = GameRoot,
        LibraryId = "library-1",
        BuildId = "42",
        State = GameInstallState.Installed,
    };

    public string InstallsDirectory => Path.Join(AppData, "installs");

    public string LeftoversDirectory => Path.Join(AppData, "leftovers");

    public string HiddenDirectory => Path.Join(GameRoot, HiddenFolderName);

    public static CancellationToken Token => TestContext.Current.CancellationToken;

    public static BackupChoice InAppData => new(BackupLocation.AppData);

    public BackupChoice InCustomFolder => new(BackupLocation.CustomFolder, CustomFolder);

    /// <summary>A harness that keeps backups where a test's location names them.</summary>
    /// <param name="location">"game folder", "app data" or "custom folder", ending in "on another drive" off the game's drive.</param>
    /// <param name="movingTo">Where the test moves the backups later, named the same way; null when it does not.</param>
    public static InstallHarness At(string location, string? movingTo = null)
    {
        var harness = new InstallHarness();
        if (location.EndsWith("another drive", StringComparison.Ordinal) || movingTo?.EndsWith("another drive", StringComparison.Ordinal) is true)
        {
            harness.PutBackupsOnAnotherVolume();
        }

        harness.Backup = harness.Choice(location);
        return harness;
    }

    /// <summary>The backup choice a location named as in <see cref="At"/> stands for.</summary>
    /// <param name="location">The location's name.</param>
    public BackupChoice Choice(string location) => location switch
    {
        _ when location.StartsWith("app data", StringComparison.Ordinal) => InAppData,
        _ when location.StartsWith("custom", StringComparison.Ordinal) => InCustomFolder,
        _ => BackupChoice.GameFolder,
    };

    /// <summary>A fresh engine over the same folders, as after a restart of the app.</summary>
    /// <param name="platform">The system the engine takes the app to run on; the one the tests run on when null.</param>
    public InstallEngine CreateEngine(AppPlatform? platform = null)
    {
        var engine = new InstallEngine(
            new InstallEngineOptions
            {
                InstanceName = "ExampleApp",
                HiddenFolderName = HiddenFolderName,
                InstallsDirectory = InstallsDirectory,
                LeftoversDirectory = LeftoversDirectory,
                BackupsDirectory = Path.Join(AppData, "backups"),
                SlowBackupCopyBytes = SlowBackupCopyBytes,
                BeforeChange = (kind, path) => BeforeChange?.Invoke(kind, path),
                Platform = platform ?? AppPlatforms.Current,
            },
            Reader, Results, new FileLockProbe(LockHolders), Probe,
            Volumes, Time, NullLogger<InstallEngine>.Instance);
        _engines.Add(engine);
        return engine;
    }

    /// <summary>The engine of another app, or another build of this one, over the same game with a data folder of its own.</summary>
    /// <param name="instanceName">The other app's instance name, which its owner file carries.</param>
    /// <param name="hiddenFolderName">The other app's hidden folder in the game, such as <c>.other-app</c>.</param>
    public InstallEngine CreateOtherApp(string instanceName, string hiddenFolderName)
    {
        var engine = new InstallEngine(
            new InstallEngineOptions
            {
                InstanceName = instanceName,
                HiddenFolderName = hiddenFolderName,
                InstallsDirectory = Path.Join(OtherAppData, instanceName, "installs"),
                LeftoversDirectory = Path.Join(OtherAppData, instanceName, "leftovers"),
                BackupsDirectory = Path.Join(OtherAppData, instanceName, "backups"),
            },
            Reader, Results, new FileLockProbe(LockHolders), Probe, Volumes,
            Time, NullLogger<InstallEngine>.Instance);
        _engines.Add(engine);
        return engine;
    }

    /// <summary>Marks a folder as an app's, as that app's owner file would.</summary>
    /// <param name="directory">The app's hidden folder; created when missing.</param>
    /// <param name="app">The instance name the owner file names.</param>
    public static void WriteOwnerFile(string directory, string app)
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Join(directory, AppFolders.OwnerFileName), $$"""{"version":1,"app":"{{app}}"}""");
    }

    public string GameFile(string relativePath) => PackagePath.ToFullPath(GameRoot, relativePath);

    public string WriteGameFile(string relativePath, string content) => WriteGameFile(relativePath, Encoding.UTF8.GetBytes(content));

    public string WriteGameFile(string relativePath, byte[] content)
    {
        var path = GameFile(relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (File.Exists(path))
        {
            File.SetAttributes(path, FileAttributes.Normal);
        }

        File.WriteAllBytes(path, content);
        return path;
    }

    public string ReadGameFile(string relativePath) => File.ReadAllText(GameFile(relativePath));

    /// <summary>Makes a folder of the game a link to another folder, or skips the test where links cannot be made.</summary>
    /// <param name="relativePath">The game-relative folder, which must not exist yet.</param>
    /// <param name="target">The folder the link leads to.</param>
    public string LinkDirectory(string relativePath, string target) =>
        _temp.CreateDirectoryLink(Path.GetRelativePath(PathCanonicalizer.Canonicalize(_temp.Path), GameFile(relativePath)), target);

    /// <summary>The kept-files records among the app's leftovers, by the id of the install whose uninstall wrote each.</summary>
    public async Task<Dictionary<Guid, InstalledFiles>> KeptFilesAsync()
    {
        var kept = new Dictionary<Guid, InstalledFiles>();
        foreach (var folder in Directory.Exists(LeftoversDirectory) ? Directory.EnumerateDirectories(LeftoversDirectory) : [])
        {
            var files = JsonSerializer.Deserialize(await File.ReadAllTextAsync(Path.Join(folder, "files.json"), Token),
                InstallationJsonContext.Default.InstalledFiles)!;
            if (files.KeptAt is not null)
            {
                kept[Guid.ParseExact(Path.GetFileName(folder), "N")] = files;
            }
        }

        return kept;
    }

    /// <summary>The file list of an install as written on disk.</summary>
    /// <param name="recordId">The install's record id.</param>
    public async Task<InstalledFiles> FilesOnDiskAsync(Guid recordId) =>
        JsonSerializer.Deserialize(await File.ReadAllTextAsync(Path.Join(InstallsDirectory, recordId.ToString("N"), "files.json"), Token),
            InstallationJsonContext.Default.InstalledFiles)!;

    public string ManifestPackage(TestPackage package) =>
        package.WriteManifestPackage(Path.Join(Packages, Guid.NewGuid().ToString("N") + ".examplemod"));

    public string Zip(TestPackage package) => package.WriteZip(Path.Join(Packages, Guid.NewGuid().ToString("N") + ".zip"));

    public InstallRequest Request(string package, BackupChoice? backup = null) => new(Game, package, backup ?? Backup, Source);

    /// <summary>A request to install several packages as one install, as a release's base and its add-ons install.</summary>
    /// <param name="parts">The packages in the order they install.</param>
    public InstallRequest Request(params InstallPart[] parts) => new(Game, parts, Backup, Source);

    /// <summary>An add-on's package, which the install may go without.</summary>
    /// <param name="package">The package file's path.</param>
    /// <param name="key">The add-on's key in the release.</param>
    public static InstallPart AddOn(string package, string key = "voices") =>
        new(package) { IsOptional = true, FeatureKey = key, FeatureName = "Example " + key, ReleaseFileId = "file-" + key };

    public Task<InstallResult> InstallAsync(string package, IProgress<InstallProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        Engine.InstallAsync(Request(package), progress, cancellationToken == default ? Token : cancellationToken);

    /// <summary>Keeps a file as if a custom step had made it.</summary>
    /// <param name="content">What the file holds.</param>
    public async Task KeepResultAsync(string content)
    {
        var file = Path.Join(Directory.CreateDirectory(Path.Join(Results.Root, "work")).FullName, "made");
        await File.WriteAllTextAsync(file, content, Token);
        (await Results.AddAsync(file, TestPackage.ContentOf(content), Token)).Should().BeNull();
    }

    /// <summary>Installs a package that must be refused, and checks that the refusal changed nothing.</summary>
    /// <param name="package">The package file's path.</param>
    public async Task<InstallBlockedException> InstallBlockedAsync(string package)
    {
        var game = Snapshot();
        var app = AppFiles();
        var install = () => InstallAsync(package);
        var blocked = (await install.Should().ThrowAsync<InstallBlockedException>()).Which;
        Snapshot().Should().BeEquivalentTo(game, "a refused install changes nothing");
        AppFiles().Should().BeEquivalentTo(app);
        return blocked;
    }

    public Task<UninstallResult> UninstallAsync(Guid recordId, CancellationToken cancellationToken = default) =>
        Engine.UninstallAsync(recordId, replacedBy: null, progress: null, cancellationToken == default ? Token : cancellationToken);

    /// <summary>Every file (hash and attributes) and folder of the game, to prove an operation left no trace.</summary>
    public Dictionary<string, string> Snapshot()
    {
        var snapshot = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in Directory.EnumerateFileSystemEntries(GameRoot, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(GameRoot, entry).Replace('\\', '/');
            snapshot[relative] = Directory.Exists(entry) ? "<dir>" : Describe(entry);
        }

        return snapshot;
    }

    /// <summary>The game without the app's own folder, whose backups are named after each install.</summary>
    public Dictionary<string, string> SnapshotOfGameFiles() =>
        Snapshot().Where(entry => !entry.Key.StartsWith(HiddenFolderName, StringComparison.Ordinal))
            .ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal);

    private static string Describe(string file)
    {
        var attributes = File.GetAttributes(file) & (FileAttributes.ReadOnly | FileAttributes.Hidden);
        try
        {
            return $"{Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file)))} {attributes}";
        }
        catch (IOException)
        {
            // A file a test holds open to lock it.
            return $"<in use> {attributes}";
        }
    }

    /// <summary>
    /// What the app keeps apart from the game: install folders, kept-files records and backups in its data and the player's
    /// folder.
    /// </summary>
    public IReadOnlyList<string> AppFiles() =>
        [.. new[] { AppData, CustomFolder }.Where(Directory.Exists)
            .SelectMany(folder => Directory.EnumerateFileSystemEntries(folder, "*", SearchOption.AllDirectories))
            .Where(entry => !PathComparison.AreSame(entry, InstallsDirectory) && !PathComparison.AreSame(entry, LeftoversDirectory))];

    /// <summary>Makes the game's volume and the app's other folders look like different drives.</summary>
    public void PutBackupsOnAnotherVolume()
    {
        Volumes.Assign(AppData, OtherVolume);
        Volumes.Assign(CustomFolder, OtherVolume);
    }

    /// <summary>Copies the game and the app's folders aside at the given change, as a crash would leave them.</summary>
    /// <param name="change">The zero-based number of the change the crash comes right before.</param>
    public void CrashAt(int change)
    {
        var count = 0;
        CrashWhen((_, _) => count++ == change);
    }

    /// <summary>Crashes at the first change of a kind, e.g. right before the record that commits an install.</summary>
    /// <param name="kind">The kind of change the crash comes right before.</param>
    public void CrashBefore(ChangeKind kind) => CrashWhen((changing, _) => changing == kind);

    /// <summary>Copies the game and the app's folders aside at the first change a test picks, as a crash would leave them.</summary>
    /// <param name="isCrash">True for the change the crash comes right before, given its kind and path.</param>
    public void CrashWhen(Func<ChangeKind, string?, bool> isCrash)
    {
        var crashed = false;
        BeforeChange = (kind, path) =>
        {
            if (!crashed && isCrash(kind, path))
            {
                crashed = true;
                foreach (var (folder, name) in Folders())
                {
                    TreeCopy.Copy(folder, Path.Join(Crashes, name));
                }
            }
        };
    }

    /// <summary>From the first change of a kind on, every write to the operation's journal fails, as on a full disk.</summary>
    /// <param name="kind">The kind of change.</param>
    /// <param name="path">The changed path; null for any.</param>
    /// <returns>Lets the journal be written again.</returns>
    [SupportedOSPlatform("windows")]
    public IDisposable FailJournalWritesFrom(ChangeKind kind, string? path = null)
    {
        var journal = new JournalLock();
        BeforeChange = (changing, changed) =>
        {
            if (changing == kind && (path is null || changed == path))
            {
                journal.Lock(Directory.EnumerateFiles(InstallsDirectory, "journal.jsonl", SearchOption.AllDirectories).Single());
            }
        };
        return journal;
    }

    /// <summary>Counts the changes an operation makes, to crash at each of them.</summary>
    /// <returns>A function that reads the count so far.</returns>
    public Func<int> CountChanges()
    {
        var count = 0;
        BeforeChange = (_, _) => count++;
        return () => count;
    }

    /// <summary>Puts back what <see cref="CrashAt"/> or <see cref="CrashBefore"/> captured, as if the process had died there.</summary>
    /// <returns>False when no crash was captured.</returns>
    public bool RestoreCrash()
    {
        BeforeChange = null;
        if (!Directory.Exists(Crashes))
        {
            return false;
        }

        foreach (var (folder, name) in Folders())
        {
            TreeCopy.Delete(folder);
            if (Directory.Exists(Path.Join(Crashes, name)))
            {
                TreeCopy.Copy(Path.Join(Crashes, name), folder);
            }
        }

        TreeCopy.Delete(Crashes);
        return true;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var engine in _engines)
        {
            await engine.DisposeAsync();
        }

        _temp.Dispose();
    }

    private (string Folder, string Name)[] Folders() => [(GameRoot, "Game"), (AppData, "AppData"), (CustomFolder, "Backups")];

    private static byte[] Change(byte[] original)
    {
        var changed = original.ToArray();
        "Save the game"u8.CopyTo(changed.AsSpan(4096));
        "Load the game"u8.CopyTo(changed.AsSpan(100_000));
        return changed;
    }

    [SupportedOSPlatform("windows")]
    private sealed class JournalLock : IDisposable
    {
        private FileStream? _stream;

        public void Lock(string journal)
        {
            if (_stream is not null)
            {
                return;
            }

            _stream = new FileStream(journal, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            // A range locked by another handle past the end refuses every write that would grow the file.
            _stream.Lock(_stream.Length, int.MaxValue);
        }

        public void Dispose() => _stream?.Dispose();
    }
}

/// <summary>Copies and removes folder trees with their attributes and times, including files others hold open for writing.</summary>
internal static class TreeCopy
{
    public static void Copy(string source, string destination)
    {
        if (!Directory.Exists(source))
        {
            return;
        }

        foreach (var directory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories).Prepend(source))
        {
            var target = Directory.CreateDirectory(Path.Join(destination, Path.GetRelativePath(source, directory)));
            target.Attributes = File.GetAttributes(directory);
        }

        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var target = Path.Join(destination, Path.GetRelativePath(source, file));
            try
            {
                using (var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var output = File.Create(target))
                {
                    input.CopyTo(output);
                }

                File.SetLastWriteTimeUtc(target, File.GetLastWriteTimeUtc(file));
                File.SetCreationTimeUtc(target, File.GetCreationTimeUtc(file));
                File.SetAttributes(target, File.GetAttributes(file));
            }
            catch (IOException)
            {
                // The game lock is held exclusively and would not survive a crash anyway.
            }
        }
    }

    public static void Delete(string folder)
    {
        if (!Directory.Exists(folder))
        {
            return;
        }

        foreach (var entry in Directory.EnumerateFileSystemEntries(folder, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(entry, File.GetAttributes(entry) & ~(FileAttributes.ReadOnly | FileAttributes.Hidden));
        }

        Directory.Delete(folder, recursive: true);
    }
}

/// <summary>Volumes by folder, so tests can put backups on "another drive" within one temporary folder.</summary>
internal sealed class FakeVolumes : IVolumes
{
    private readonly List<(string Folder, string Volume)> _volumes = [];

    public Dictionary<string, long> Available { get; } = [];

    public HashSet<string> Detached { get; } = [];

    public HashSet<string> NetworkFolders { get; } = new(PathComparison.Comparer);

    public void Assign(string folder, string volume) => _volumes.Add((PathComparison.Normalize(folder), volume));

    public string? GetVolumeId(string path) =>
        _volumes.Where(volume => PathComparison.IsWithin(volume.Folder, path)).MaxBy(volume => volume.Folder.Length).Volume
        ?? "VOLUME-SYSTEM";

    /// <summary>While reset, looking at a volume blocks, as on a drive that does not answer.</summary>
    public ManualResetEventSlim Answering { get; } = new(initialState: true);

    public bool IsAttached(string volumeId)
    {
        Answering.Wait();
        return !Detached.Contains(volumeId);
    }

    public long? GetAvailableBytes(string path) =>
        GetVolumeId(path) is { } volume && Available.TryGetValue(volume, out var available) ? available : null;

    public bool IsNetworkPath(string path) => NetworkFolders.Any(folder => PathComparison.IsWithin(folder, path));
}

/// <summary>What the store and the running processes say about the game when an operation asks.</summary>
internal sealed class FakeGameProbe : IGameProbe
{
    public GameInstallState State { get; set; } = GameInstallState.Installed;

    public GameStateReason Reason { get; set; }

    public bool IsStale { get; set; }

    /// <summary>The store no longer lists the game.</summary>
    public bool IsGone { get; set; }

    public ValueList<RunningProcess> Running { get; set; } = [];

    public string InstallDirectory { get; set; } = "unused";

    public string? BuildId { get; set; } = "42";

    public ValueList<string> Languages { get; set; } = [];

    public ValueList<string> Content { get; set; } = [];

    /// <summary>Runs when an operation looks at the game, which it does last before its first change.</summary>
    public Action? OnProbe { get; set; }

    public void Runs(params string[] names) =>
        Running = [.. names.Select((name, index) => new RunningProcess(1000 + index, name, ExecutablePath: null))];

    public Task<GameProbe> ProbeAsync(GameKey key, CancellationToken cancellationToken)
    {
        OnProbe?.Invoke();
        return Task.FromResult(new GameProbe(key, IsGone ? null : new InstalledGame
        {
            Key = key,
            Name = "Example Game",
            InstallDirectory = InstallDirectory,
            LibraryId = "library-1",
            BuildId = BuildId,
            Languages = Languages,
            Content = Content,
            State = State,
            Reason = Reason,
            IsStale = IsStale,
        }, Running));
    }
}

internal sealed class FakeLockHolders : ILockHolderSource
{
    private readonly ConcurrentDictionary<string, bool> _held = new(PathComparison.Comparer);

    /// <summary>Opens a file as a running game would, which the system then names as its holder.</summary>
    /// <param name="path">The file to hold.</param>
    /// <returns>Closes the file when disposed.</returns>
    public IDisposable Hold(string path)
    {
        var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var key = PathCanonicalizer.Canonicalize(path);
        _held[key] = true;
        return new Release(() =>
        {
            _held.TryRemove(key, out _);
            file.Dispose();
        });
    }

    public IReadOnlyList<FileHolder> FindHolders(IReadOnlyList<string> paths) =>
        [.. paths.Where(path => _held.ContainsKey(PathCanonicalizer.Canonicalize(path))).Select(path => new FileHolder("Example.exe", path))];

    private sealed class Release(Action release) : IDisposable
    {
        public void Dispose() => release();
    }
}
