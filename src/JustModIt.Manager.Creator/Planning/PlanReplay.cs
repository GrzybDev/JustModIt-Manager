using JustModIt.Manager.Core.Installation;
using JustModIt.Manager.Core.Packages;
using JustModIt.Manager.Creator.Comparison;

namespace JustModIt.Manager.Creator.Planning;

/// <summary>A file the author declared as one the package's software writes while the game runs, before the plan checks it.</summary>
/// <param name="Path">The game-relative path, spelt as the game spells it where it can.</param>
/// <param name="Kind">Whether the game has the file or the software creates it.</param>
/// <param name="FromChoice">A file of the comparison declared with <see cref="FileChoice.Runtime"/>.</param>
internal sealed record RuntimeDeclaration(string Path, RuntimeFileKind Kind, bool FromChoice)
{
    /// <inheritdoc cref="PlannedRuntimeFile.Tool"/>
    public string? Tool { get; init; }
}

/// <summary>
/// Plays the operations over the listed game folder without touching a file, the way the installer replays a manifest:
/// each sees the game as the ones before it left it, and one that cannot run is reported and not played.
/// </summary>
internal sealed partial class PlanReplay
{
    private readonly FolderComparison _comparison;
    private readonly GameIndex _game;

    // A path missing here is as the game has it.
    private readonly Dictionary<string, PathState> _overlay = new(PackagePath.Comparer);
    private readonly HashSet<string> _createdDirectories = new(PackagePath.Comparer);
    private readonly List<PlanFinding> _findings = [];
    private int _index;

    private PlanReplay(FolderComparison comparison)
    {
        _comparison = comparison;
        _game = comparison.Game;
    }

    private enum Origin
    {
        Absent,

        /// <summary>The game's own file, untouched so far.</summary>
        Game,

        /// <summary>An earlier operation put a file there: the author's, or a game file it renamed.</summary>
        Written,

        Deleted,

        /// <summary>An earlier operation renamed the file away.</summary>
        RenamedAway,

        /// <summary>The base the package is an add-on of put a file there, which the add-on may write over.</summary>
        Base,
    }

    /// <summary>Replays the operations in order over the comparison's game listing, then checks the declared files on the result.</summary>
    /// <param name="comparison">Gives the game listing and the author's files.</param>
    /// <param name="operations">In the order the package runs them.</param>
    /// <param name="declarations">The files the package's software writes while the game runs; null for none.</param>
    /// <param name="keptPaths">Game paths that an undone test left as the software wrote them; null for none.</param>
    /// <param name="seed">The resolved operations of the base the package is an add-on of, which run before it; null for a base.</param>
    /// <returns>The operations with the files they rely on, the declared files, and what keeps them from running.</returns>
    public static (List<PlannedOperation> Operations, List<PlanFinding> Findings, List<PlannedRuntimeFile> RuntimeFiles) Run(
        FolderComparison comparison, IReadOnlyList<PlannedOperation> operations, IReadOnlyList<RuntimeDeclaration>? declarations = null,
        IReadOnlySet<string>? keptPaths = null, IReadOnlyList<PlannedOperation>? seed = null)
    {
        var replay = new PlanReplay(comparison);
        // The add-on's comparison knows only the game, so the base's files come from the base's plan.
        foreach (var operation in seed ?? [])
        {
            if (operation.Kind == OperationKind.Delete)
            {
                replay._overlay[operation.Path] = new PathState(Origin.Deleted, null);
                continue;
            }

            if (operation.Kind == OperationKind.Custom)
            {
                replay.WriteResults(operation, Origin.Base);
                continue;
            }

            var made = operation.From is { } moved ? replay.StateOf(moved).MadeBy : null;
            replay.Write(operation.Path, operation.SourceFile ?? operation.Original, Origin.Base, made);
            if (operation.From is { } from)
            {
                replay._overlay[from] = new PathState(Origin.RenamedAway, null);
            }
        }

        if (operations.Count == 0)
        {
            replay._findings.Add(new PlanFinding(FindingKind.EmptyPackage));
        }

        var resolved = new List<PlannedOperation>(operations.Count);
        for (replay._index = 0; replay._index < operations.Count; replay._index++)
        {
            resolved.Add(replay.Play(operations[replay._index]));
        }

        var runtime = replay.Declare(declarations ?? [], resolved, keptPaths ?? new HashSet<string>());
        return (resolved, replay._findings, runtime);
    }

    // On the game as the whole package leaves it: the software runs only once everything is installed.
    private List<PlannedRuntimeFile> Declare(IReadOnlyList<RuntimeDeclaration> declarations, List<PlannedOperation> operations,
        IReadOnlySet<string> keptPaths)
    {
        if (declarations.Count > RuntimeFile.MaxPerPackage)
        {
            _findings.Add(new PlanFinding(FindingKind.TooManyRuntimePaths));
        }

        var declared = new HashSet<string>(PackagePath.Comparer);
        var planned = new List<PlannedRuntimeFile>(declarations.Count);
        for (var i = 0; i < declarations.Count; i++)
        {
            var (path, kind, fromChoice) = declarations[i];
            var game = _game.TryGetFile(path, out var file) ? new FileReference(file.FullPath, file.Stamp) : null;
            var written = operations.Any(operation =>
                operation.Writes.Concat([operation.Path, operation.From ?? operation.Path]).Contains(path, PackagePath.Comparer));
            planned.Add(new PlannedRuntimeFile(path, kind, game, written, fromChoice) { Tool = declarations[i].Tool });
            if (RuntimePathProblem(path, _game.HiddenFolderName) is { } problem)
            {
                AddRuntime(problem, i, path);
                continue;
            }

            if (_game.CaseTwinOf(path) is (var first, var second))
            {
                AddRuntime(FindingKind.GameCaseTwins, i, first, related: second);
                continue;
            }

            if (!declared.Add(path))
            {
                AddRuntime(FindingKind.DuplicatePath, i, path);
                continue;
            }

            if (IsBlocked(path))
            {
                AddRuntime(FindingKind.PathConflict, i, path);
                continue;
            }

            // A module needs the file as the store ships it, as a patch does.
            if (operations.Any(operation => (operation.Kind == OperationKind.Patch && PackagePath.Comparer.Equals(operation.Path, path))
                || operation.Item?.Inputs.Any(input => PackagePath.Comparer.Equals(input.Path, path)) == true))
            {
                AddRuntime(FindingKind.RuntimeFilePatched, i, path);
            }

            switch (kind)
            {
                case RuntimeFileKind.ChangesGameFile when game is null && StateOf(path).Origin is not (Origin.Written or Origin.Base):
                    AddRuntime(FindingKind.GameFileMissing, i, path, NearestTo(path));
                    break;
                case RuntimeFileKind.ChangesGameFile when keptPaths.Contains(path):
                    AddRuntime(FindingKind.RuntimeFileKept, i, path);
                    break;
                case RuntimeFileKind.CreatesFile when game is not null && !written:
                    AddRuntime(FindingKind.RuntimeFileInGame, i, path);
                    break;
                case var _ when file is not null && _comparison.ContentOf(file) == GameContent.Altered:
                    AddRuntime(FindingKind.RuntimeFileAltered, i, path);
                    break;
            }
        }

        return planned;
    }

    private PlannedOperation Play(PlannedOperation operation) => operation.Kind switch
    {
        OperationKind.Copy => Copy(operation),
        OperationKind.Patch => Patch(operation),
        OperationKind.Rename => Rename(operation),
        OperationKind.Custom => Custom(operation),
        _ => Delete(operation),
    };

    private PlannedOperation Copy(PlannedOperation operation)
    {
        var source = SourceOf(operation, operation.Source);
        if (!IsValidInGame(operation, operation.Path) || source is null)
        {
            return operation with { SourceFile = source };
        }

        var state = StateOf(operation.Path);
        if (state.Origin == Origin.Written)
        {
            Add(FindingKind.DuplicatePath, operation, operation.Path);
        }

        if (!CanHoldFile(operation, operation.Path))
        {
            return operation with { SourceFile = source };
        }

        // Content a rename moved elsewhere is kept, so only content overwritten or deleted in place is replaced.
        var replaces = state.Origin is Origin.Game or Origin.Deleted && _game.TryGetFile(operation.Path, out var game) ? game : null;
        Write(operation.Path, source);
        return operation with
        {
            SourceFile = source,
            Replaces = replaces,
            ReplacesOriginal = replaces is not null && _comparison.ContentOf(replaces) == GameContent.Original,
        };
    }

    private PlannedOperation Patch(PlannedOperation operation)
    {
        var source = SourceOf(operation, operation.Source);
        if (!IsValidInGame(operation, operation.Path))
        {
            return operation with { SourceFile = source };
        }

        // Both are reported, so the author can fix them in one go.
        var held = HeldFile(operation, operation.Path);
        if (held?.MadeBy is not null)
        {
            Add(FindingKind.PatchOfStepResult, operation, operation.Path);
        }

        if (source is null || held?.Content is not { } original)
        {
            return operation with { SourceFile = source };
        }

        Write(operation.Path, source);
        return operation with { SourceFile = source, Original = original };
    }

    private PlannedOperation Rename(PlannedOperation operation)
    {
        var from = operation.From ?? string.Empty;
        if (!(IsValidInGame(operation, from) & IsValidInGame(operation, operation.Path)))
        {
            return operation;
        }

        if (PackagePath.Comparer.Equals(from, operation.Path))
        {
            Add(FindingKind.ConflictingOperations, operation, from);
            return operation;
        }

        if (HeldFile(operation, from) is not { } moved || !CanHoldFile(operation, operation.Path))
        {
            return operation;
        }

        switch (StateOf(operation.Path).Origin)
        {
            case Origin.Game:
                Add(FindingKind.RenameOverwritesFile, operation, operation.Path);
                break;
            case Origin.Written:
                Add(FindingKind.DuplicatePath, operation, operation.Path);
                break;
        }

        if (moved.MadeBy is not null)
        {
            CheckResult(operation, operation.Path);
        }

        Write(operation.Path, moved.Content, madeBy: moved.MadeBy);
        _overlay[from] = new PathState(Origin.RenamedAway, null);
        return operation with { Original = moved.Content };
    }

    private PlannedOperation Delete(PlannedOperation operation)
    {
        if (!IsValidInGame(operation, operation.Path))
        {
            return operation;
        }

        if (_game.IsDirectory(operation.Path) || _createdDirectories.Contains(operation.Path))
        {
            Add(FindingKind.PathConflict, operation, operation.Path);
            return operation;
        }

        var state = StateOf(operation.Path);
        if (HeldFile(operation, operation.Path) is null)
        {
            return operation;
        }

        // Deleting what the package itself wrote undoes an earlier operation.
        if (state.Origin == Origin.Written)
        {
            Add(FindingKind.ConflictingOperations, operation, operation.Path);
        }

        _overlay[operation.Path] = new PathState(Origin.Deleted, null);
        return operation;
    }

    private PathState StateOf(string path) =>
        _overlay.TryGetValue(path, out var state) ? state
        : _game.TryGetFile(path, out var file) ? new PathState(Origin.Game, new FileReference(file.FullPath, file.Stamp))
        : new PathState(Origin.Absent, null);

    // What the path holds at this point, a file on disk or one a custom step makes; reports why there is none.
    private PathState? HeldFile(PlannedOperation operation, string path)
    {
        var state = StateOf(path);
        switch (state.Origin)
        {
            case Origin.Absent when _game.TryGetUnlisted(path, out _):
                Add(FindingKind.GameFileNotFromStore, operation, path);
                return null;
            case Origin.Absent:
                Add(FindingKind.GameFileMissing, operation, path, NearestTo(path));
                return null;
            case Origin.Deleted or Origin.RenamedAway:
                Add(FindingKind.FileRemovedEarlier, operation, path);
                return null;
            default:
                return state;
        }
    }

    private FileReference? SourceOf(PlannedOperation operation, string? path)
    {
        var source = path ?? string.Empty;
        if (!IsValid(operation, source))
        {
            return null;
        }

        if (_comparison.FindAuthorFile(source) is { AuthorPath: { } authorPath, Author: { } stamp })
        {
            return new FileReference(_comparison.AuthorFullPath(authorPath), stamp);
        }

        Add(FindingKind.AuthorFileMissing, operation, source);
        return null;
    }

    private bool IsValid(PlannedOperation operation, string path)
    {
        if (PathProblem(path, _game.HiddenFolderName) is { } problem)
        {
            Add(problem, operation, path);
            return false;
        }

        return true;
    }

    // Of two entries that differ only in letter case, which one the game reads is not clear, so a game path may cross neither.
    private bool IsValidInGame(PlannedOperation operation, string path)
    {
        if (!IsValid(operation, path))
        {
            return false;
        }

        if (_game.CaseTwinOf(path) is not (var first, var second))
        {
            return true;
        }

        Add(FindingKind.GameCaseTwins, operation, first, related: second);
        return false;
    }

    /// <summary>What keeps a path from being declared as a file the package's software writes; null when nothing does.</summary>
    /// <param name="path">The game-relative path.</param>
    /// <param name="hiddenFolderName">The name of the app's own folder in the game.</param>
    internal static FindingKind? RuntimePathProblem(string path, string hiddenFolderName) =>
        // A file the software has not created yet keeps the name it is given, which a short name would never meet.
        PathProblem(path, hiddenFolderName) ?? (PackagePath.HasShortName(path) ? FindingKind.InvalidPath : null);

    private static FindingKind? PathProblem(string path, string hiddenFolderName) => PackagePath.Check(path) switch
    {
        PackagePathCheck.EscapesFolder => FindingKind.PathEscapesFolder,
        PackagePathCheck.Invalid => FindingKind.InvalidPath,
        // The installer refuses all of them, so a package holding one could not be installed anywhere.
        _ when AppFolders.IsReservedTopFolder(PackagePath.FirstSegment(path), hiddenFolderName) || AppFolders.WouldMark(path) =>
            FindingKind.ReservedPath,
        _ => null,
    };

    private bool CanHoldFile(PlannedOperation operation, string path)
    {
        var blocked = IsBlocked(path);
        if (blocked)
        {
            Add(FindingKind.PathConflict, operation, path);
        }

        return !blocked;
    }

    // A folder cannot become a file, and a file cannot hold other files.
    private bool IsBlocked(string path)
    {
        var blocked = _game.IsDirectory(path) || _createdDirectories.Contains(path);
        for (var directory = GameIndex.DirectoryOf(path); !blocked && directory.Length > 0; directory = GameIndex.DirectoryOf(directory))
        {
            blocked = StateOf(directory).Origin is Origin.Game or Origin.Written or Origin.Base;
        }

        return blocked;
    }

    private void Write(string path, FileReference? content, Origin origin = Origin.Written, StepOutput? madeBy = null)
    {
        _overlay[path] = new PathState(origin, content, madeBy);
        var directory = GameIndex.DirectoryOf(path);
        while (directory.Length > 0 && !_game.IsDirectory(directory) && _createdDirectories.Add(directory))
        {
            directory = GameIndex.DirectoryOf(directory);
        }
    }

    // A slip in a name is likelier than one in a folder, so a near name in the path's own folder goes first. An operation
    // can rely only on the files there at its point of the package, which earlier ones may have written or removed.
    private string? NearestTo(string path)
    {
        var folder = GameIndex.DirectoryOf(path);
        var name = GameIndex.NameOf(path);
        var written = _overlay.Where(entry => entry.Value.Origin is Origin.Written or Origin.Base).Select(entry => entry.Key).ToList();
        var nearName = _game.FilesIn(folder).Select(file => file.Path)
            .Concat(written.Where(other => PackagePath.Comparer.Equals(GameIndex.DirectoryOf(other), folder)));
        var sameName = _game.FoldersWith(name).Select(other => _game.Spell(other.Length == 0 ? name : other + PackagePath.Separator + name))
            .Concat(written.Where(other => PackagePath.Comparer.Equals(GameIndex.NameOf(other), name)));
        return Nearest(nearName, GameIndex.NameOf, name, Math.Max(1, name.Length / 4))
            ?? Nearest(sameName, GameIndex.DirectoryOf, folder, int.MaxValue);
    }

    private string? Nearest(IEnumerable<string> candidates, Func<string, string> part, string typed, int limit) =>
        candidates.Where(candidate => StateOf(candidate).Origin is Origin.Game or Origin.Written or Origin.Base)
            .Select(candidate => (Path: candidate, Distance: Distance(part(candidate), typed)))
            .Where(candidate => candidate.Distance <= limit)
            .OrderBy(candidate => candidate.Distance)
            .ThenBy(candidate => candidate.Path, PackagePath.Comparer)
            .Select(candidate => candidate.Path)
            .FirstOrDefault();

    // Letter case does not count, as game paths ignore it, and two swapped letters, a frequent slip, count as one edit.
    private static int Distance(string first, string second)
    {
        var a = first.ToUpperInvariant();
        var b = second.ToUpperInvariant();
        var edits = new int[a.Length + 1][];
        for (var i = 0; i <= a.Length; i++)
        {
            edits[i] = new int[b.Length + 1];
            edits[i][0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                edits[i][j] = i == 0 ? j
                    : Math.Min(Math.Min(edits[i - 1][j] + 1, edits[i][j - 1] + 1), edits[i - 1][j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1])
                {
                    edits[i][j] = Math.Min(edits[i][j], edits[i - 2][j - 2] + 1);
                }
            }
        }

        return edits[a.Length][b.Length];
    }

    private void Add(FindingKind kind, PlannedOperation operation, string path, string? suggested = null, string? related = null) =>
        _findings.Add(new PlanFinding(kind, path)
        {
            OperationIndex = _index,
            StepIndex = operation.StepIndex,
            SuggestedPath = suggested,
            RelatedPath = related,
        });

    private void AddRuntime(FindingKind kind, int index, string path, string? suggested = null, string? related = null) =>
        _findings.Add(new PlanFinding(kind, path) { RuntimeIndex = index, SuggestedPath = suggested, RelatedPath = related });

    // Content is null for a file that a custom step makes, which MadeBy then names.
    private readonly record struct PathState(Origin Origin, FileReference? Content, StepOutput? MadeBy = null);
}
