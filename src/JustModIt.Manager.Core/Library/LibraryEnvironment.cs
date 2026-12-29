namespace JustModIt.Manager.Core.Library;

/// <summary>The user's folders that stores and launchers are found relative to.</summary>
public sealed record LibraryEnvironment
{
    public required AppPlatform Platform { get; init; }

    public required string HomeDirectory { get; init; }

    /// <summary>Windows only.</summary>
    public string? ProgramFilesX86 { get; init; }

    /// <summary>The roaming application data folder on Windows.</summary>
    public string? ApplicationData { get; init; }

    /// <summary>The application data folder on Windows that stays on this computer.</summary>
    public string? LocalApplicationData { get; init; }

    /// <summary>The application data folder shared by every user on Windows (<c>%ProgramData%</c>).</summary>
    public string? ProgramData { get; init; }

    /// <summary><c>XDG_DATA_HOME</c>, when it is set to an absolute path.</summary>
    public string? XdgDataHome { get; init; }

    /// <summary><c>XDG_CONFIG_HOME</c>, when it is set to an absolute path.</summary>
    public string? XdgConfigHome { get; init; }

    /// <summary>The folder of the user's data on Linux: <see cref="XdgDataHome"/>, else <c>~/.local/share</c>.</summary>
    public string DataDirectory => XdgDataHome ?? Path.Join(HomeDirectory, ".local", "share");

    /// <summary>The folder of the user's settings on Linux: <see cref="XdgConfigHome"/>, else <c>~/.config</c>.</summary>
    public string ConfigDirectory => XdgConfigHome ?? Path.Join(HomeDirectory, ".config");

    /// <summary><c>SNAP_USER_DATA</c>, when it is set to an absolute path.</summary>
    public string? SnapUserData { get; init; }

    /// <summary><c>LEGENDARY_CONFIG_PATH</c>, when it is set to an absolute path.</summary>
    public string? LegendaryConfigPath { get; init; }

    /// <summary>The folders of <c>PATH</c> that are absolute, where a launcher's own program is looked for.</summary>
    public IReadOnlyList<string> ProgramFolders { get; init; } = [];

    /// <summary>
    /// The system's data folders on Linux, which hold what it installed for every user, such as its desktop sessions:
    /// <c>XDG_DATA_DIRS</c>, else <c>/usr/local/share</c> and <c>/usr/share</c>; none elsewhere.
    /// </summary>
    public IReadOnlyList<string> SystemDataFolders { get; init; } = [];

    /// <summary>Reads the current user's folders and environment variables.</summary>
    public static LibraryEnvironment ForCurrentUser() => new()
    {
        Platform = AppPlatforms.Current,
        HomeDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify),
        ProgramFilesX86 = FullyQualifiedOrNull(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86,
            Environment.SpecialFolderOption.DoNotVerify)),
        ApplicationData = FullyQualifiedOrNull(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData,
            Environment.SpecialFolderOption.DoNotVerify)),
        LocalApplicationData = FullyQualifiedOrNull(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolderOption.DoNotVerify)),
        ProgramData = OperatingSystem.IsWindows()
            ? FullyQualifiedOrNull(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData,
                Environment.SpecialFolderOption.DoNotVerify))
            : null,
        XdgDataHome = FullyQualifiedOrNull(Environment.GetEnvironmentVariable("XDG_DATA_HOME")),
        XdgConfigHome = FullyQualifiedOrNull(Environment.GetEnvironmentVariable("XDG_CONFIG_HOME")),
        SnapUserData = FullyQualifiedOrNull(Environment.GetEnvironmentVariable("SNAP_USER_DATA")),
        LegendaryConfigPath = FullyQualifiedOrNull(Environment.GetEnvironmentVariable("LEGENDARY_CONFIG_PATH")),
        ProgramFolders = FullyQualifiedFolders("PATH"),
        SystemDataFolders = !OperatingSystem.IsLinux() ? []
            : FullyQualifiedFolders("XDG_DATA_DIRS") is [_, ..] folders ? folders
            : ["/usr/local/share", "/usr/share"],
    };

    private static string[] FullyQualifiedFolders(string variable) =>
        [.. (Environment.GetEnvironmentVariable(variable) ?? "").Split(Path.PathSeparator).Where(Path.IsPathFullyQualified)];

    // The XDG specification says to ignore relative values, which would otherwise resolve against the current folder.
    private static string? FullyQualifiedOrNull(string? path) =>
        !string.IsNullOrEmpty(path) && Path.IsPathFullyQualified(path) ? path : null;
}
