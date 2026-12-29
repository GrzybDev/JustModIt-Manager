using System.Collections.Frozen;
using System.Text.RegularExpressions;

namespace JustModIt.Manager.Core.Packages;

/// <summary>
/// The names under which a system or a game runs a file as code, which no file that a package's modules make may have, since
/// nobody can look at such a file before the install.
/// </summary>
public static partial class ProgramNames
{
    /// <summary>How many of a file's first bytes <see cref="StartsLikeProgram"/> needs.</summary>
    public const int StartLength = 4;

    private static readonly FrozenSet<string> Extensions = FrozenSet.Create(StringComparer.OrdinalIgnoreCase,
        ".exe", ".com", ".scr", ".pif", ".bat", ".cmd", ".ps1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".hta", ".msc", ".msi", ".lnk", ".url",
        ".jar", ".dll", ".ocx", ".sys", ".cpl", ".asi", ".node", ".pyd", ".so", ".dylib", ".sh", ".x86", ".x86_64", ".appimage", ".desktop");

    /// <summary>Whether a file's name makes it a program, a library or a script.</summary>
    /// <param name="path">The file's path or name.</param>
    public static bool IsProgram(string path) => Extensions.Contains(ExtensionOf(path));

    /// <summary>Whether a file's first bytes are those of a program or a script, whatever its name.</summary>
    /// <param name="start">The first <see cref="StartLength"/> bytes, or all of a shorter file.</param>
    public static bool StartsLikeProgram(ReadOnlySpan<byte> start) =>
        start.StartsWith("MZ"u8) || start.StartsWith("\u007fELF"u8) || start.StartsWith("#!"u8);

    /// <summary>A file's extension without the version a Linux library carries after it, as in <c>libexample.so.1.2</c>.</summary>
    /// <param name="path">The file's path or name.</param>
    public static string ExtensionOf(string path) => Path.GetExtension(VersionSuffix().Replace(path, ""));

    [GeneratedRegex(@"(\.[0-9]+)+$", RegexOptions.CultureInvariant)]
    private static partial Regex VersionSuffix();
}
