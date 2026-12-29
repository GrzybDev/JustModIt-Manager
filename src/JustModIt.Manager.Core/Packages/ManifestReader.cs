using System.Globalization;
using System.Text.Json;
using System.Text.Unicode;
using JustModIt.Manager.Core.IO;

namespace JustModIt.Manager.Core.Packages;

internal static class ManifestReader
{
    private const string FormatVersionProperty = "formatVersion";
    private const string RequiresProperty = "requires";
    private const string OperationsProperty = "operations";
    private const string TypeProperty = "type";
    private const string ThirdPartyNoticesProperty = "thirdPartyNotices";
    private const string RuntimeFilesProperty = "runtimeFiles";
    private const string RuntimeFoldersProperty = "runtimeFolders";
    private const string TargetsProperty = "targets";
    private const string FoldersProperty = "folders";
    private const string OnlyProperty = "only";
    private const string AlternativesProperty = "alternatives";
    private const string ModulesProperty = "modules";

    /// <summary>Reads a package's manifest, refusing one made for a newer app before anything else.</summary>
    /// <param name="json">The bytes of <c>manifest.json</c>, with or without a byte order mark.</param>
    /// <param name="supported">What the app can install; null for <see cref="PackageCapabilities.Supported"/>.</param>
    /// <exception cref="InvalidPackageException">The manifest is malformed or made for a newer app.</exception>
    public static PackageManifest Parse(ReadOnlyMemory<byte> json, IReadOnlySet<string>? supported = null)
    {
        supported ??= PackageCapabilities.Supported;
        json = Utf8Json.WithoutByteOrderMark(json);
        // The parser checks UTF-8 only when a string is read, which would otherwise fail with another exception type.
        if (!Utf8.IsValid(json.Span))
        {
            throw Invalid("encoding");
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            CheckVersionAndCapabilities(document.RootElement, supported);
            var manifest = document.RootElement.Deserialize(PackageJsonContext.Default.PackageManifest) ?? throw Invalid("null");
            // The serializer checks the nullability of properties but not of list items.
            return manifest.ThirdPartyNotices is not { } notices
                || (notices.Count <= ThirdPartyNotice.MaxPerPackage && notices.All(notice => notice?.IsValid() == true))
                    ? WithCheckedModules(WithCheckedRuntimeFolders(WithCheckedRuntimeFiles(manifest)), supported)
                    : throw Invalid(ThirdPartyNoticesProperty);
        }
        catch (JsonException exception)
        {
            throw new InvalidPackageException(PackageError.InvalidManifest, exception.Message, exception);
        }
    }

    /// <summary>
    /// Whether the JSON looks like a package manifest at all, for telling a package from a plain archive that happens to
    /// hold a file named like one.
    /// </summary>
    /// <param name="json">The bytes of the archive's root <c>manifest.json</c>.</param>
    public static bool DeclaresFormatVersion(ReadOnlyMemory<byte> json)
    {
        try
        {
            using var document = JsonDocument.Parse(Utf8Json.WithoutByteOrderMark(json));
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty(FormatVersionProperty, out _);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    // Runs before full deserialisation, so a package made for a newer app says "update" instead of "damaged".
    private static void CheckVersionAndCapabilities(JsonElement root, IReadOnlySet<string> supported)
    {
        var required = new HashSet<string>(StringComparer.Ordinal);
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty(FormatVersionProperty, out var version)
            || version.ValueKind != JsonValueKind.Number
            || !version.TryGetInt32(out var formatVersion))
        {
            throw Invalid(FormatVersionProperty);
        }

        if (formatVersion != PackageManifest.CurrentFormatVersion)
        {
            throw new InvalidPackageException(PackageError.UnsupportedFormatVersion,
                formatVersion.ToString(CultureInfo.InvariantCulture));
        }

        if (root.TryGetProperty(RequiresProperty, out var requires) && requires.ValueKind != JsonValueKind.Null)
        {
            if (requires.ValueKind != JsonValueKind.Array)
            {
                throw Invalid(RequiresProperty);
            }

            foreach (var capability in requires.EnumerateArray())
            {
                var name = capability.ValueKind == JsonValueKind.String ? capability.GetString() : null;
                RequireSupported(name, RequiresProperty, supported);
                required.Add(name!);
            }
        }

        CheckDeclarations(root, RuntimeFilesProperty, PackageCapabilities.RuntimeFiles, required);
        CheckDeclarations(root, RuntimeFoldersProperty, PackageCapabilities.RuntimeFolders, required);
        CheckDeclarations(root, ModulesProperty, PackageCapabilities.WasiSandbox, required);

        // What is no list or no object here is left for the serializer to refuse.
        if (root.TryGetProperty(TargetsProperty, out var targets) && targets.ValueKind == JsonValueKind.Array)
        {
            foreach (var target in targets.EnumerateArray().Where(target => target.ValueKind == JsonValueKind.Object))
            {
                CheckDeclarations(target, FoldersProperty, PackageCapabilities.TargetFolders, required);
            }
        }

        if (!root.TryGetProperty(OperationsProperty, out var operations) || operations.ValueKind != JsonValueKind.Array)
        {
            throw Invalid(OperationsProperty);
        }

        foreach (var operation in operations.EnumerateArray())
        {
            if (operation.ValueKind != JsonValueKind.Object
                || !operation.TryGetProperty(TypeProperty, out var type)
                || type.ValueKind != JsonValueKind.String
                || type.GetString() is not { Length: > 0 } name)
            {
                throw Invalid(TypeProperty);
            }

            RequireSupported(PackageCapabilities.ForOperation(name), TypeProperty, supported);
            CheckDeclarations(operation, OnlyProperty, PackageCapabilities.TargetsOnly, required);
            CheckDeclarations(operation, AlternativesProperty, PackageCapabilities.PatchAlternatives, required);
        }
    }

    // An app that ignored such a list would install the package wrongly, say without ever undoing what its software changes,
    // in folders the game does not have or with another store's steps, which is why the list needs its capability while
    // notices do not.
    private static void CheckDeclarations(JsonElement owner, string property, string capability, HashSet<string> required)
    {
        if (!owner.TryGetProperty(property, out var list) || list.ValueKind == JsonValueKind.Null)
        {
            return;
        }

        if (list.ValueKind != JsonValueKind.Array)
        {
            throw Invalid(property);
        }

        if (list.GetArrayLength() > 0 && !required.Contains(capability))
        {
            throw Invalid(RequiresProperty);
        }
    }

    private static PackageManifest WithCheckedModules(PackageManifest manifest, IReadOnlySet<string> supported)
    {
        if (manifest.Modules is not { } modules)
        {
            return manifest;
        }

        if (!modules.All(module => module is not null && StepArguments.IsName(module.Id) && ManifestSteps.IsSha256(module.Sha256)
                && (module.Source is null || manifest.ThirdPartyNotices?.Any(notice => notice.Name == module.Notice) == true))
            || modules.DistinctBy(module => module.Id).Count() != modules.Count)
        {
            throw Invalid(ModulesProperty);
        }

        return modules.FirstOrDefault(module =>
            module.Source is null && !supported.Contains(PackageCapabilities.ForModule(module.Id, module.Sha256))) is { } unknown
                ? throw new InvalidPackageException(PackageError.UnsupportedCapability, $"module:{unknown.Id}")
                : manifest with { Modules = [.. modules.Select(module => module with { Sha256 = module.Sha256.ToLowerInvariant() })] };
    }

    private static PackageManifest WithCheckedRuntimeFiles(PackageManifest manifest)
    {
        if (manifest.RuntimeFiles is not { } files)
        {
            return manifest;
        }

        return files.Count <= RuntimeFile.MaxPerPackage && files.All(file => file is not null)
            ? manifest with { RuntimeFiles = [.. files.Select(Checked)] }
            : throw Invalid(RuntimeFilesProperty);
    }

    private static PackageManifest WithCheckedRuntimeFolders(PackageManifest manifest) =>
        manifest.RuntimeFolders is not { } folders
            ? manifest
            : folders.Count <= RuntimeFolder.MaxPerPackage && folders.All(folder => folder is not null)
                ? manifest with { RuntimeFolders = [.. folders.Select(Checked)] }
                : throw Invalid(RuntimeFoldersProperty);

    private static RuntimeFolder Checked(RuntimeFolder folder) =>
        PackagePath.IsValid(folder.Path) && !PackagePath.HasShortName(folder.Path)
            ? folder
            : throw new InvalidPackageException(PackageError.InvalidPath, folder.Path);

    private static RuntimeFile Checked(RuntimeFile file)
    {
        if (!PackagePath.IsValid(file.Path) || PackagePath.HasShortName(file.Path))
        {
            throw new InvalidPackageException(PackageError.InvalidPath, file.Path);
        }

        if (file.Originals is not { } originals)
        {
            return file;
        }

        return originals.Count is > 0 and <= RuntimeFile.MaxOriginals
            && originals.All(original => original is { Size: >= 0 } && ManifestSteps.IsSha256(original.Sha256))
                ? file with { Originals = [.. originals.Select(original => original with { Sha256 = original.Sha256.ToLowerInvariant() })] }
                : throw Invalid(RuntimeFilesProperty);
    }

    private static void RequireSupported(string? capability, string property, IReadOnlySet<string> supported)
    {
        if (string.IsNullOrEmpty(capability))
        {
            throw Invalid(property);
        }

        if (!supported.Contains(capability))
        {
            throw new InvalidPackageException(PackageError.UnsupportedCapability, capability);
        }
    }

    private static InvalidPackageException Invalid(string detail) => new(PackageError.InvalidManifest, detail);
}
