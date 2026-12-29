using System.Text.Json;
using JustModIt.Manager.Core.Packages;

namespace JustModIt.Manager.Core.Tests.Packages;

public sealed class PackageManifestTests
{
    private const string Example = """
        {
          "formatVersion": 1,
          "id": "6f0c9f8e-3b1a-4a55-9d0e-2f5b1c7a9e10",
          "title": "Example package",
          "version": "1.2",
          "authors": ["Example Team"],
          "targets": [ { "store": "steam", "id": "1000", "buildId": "42" }, { "store": "gog", "id": "18446744073709551615" } ],
          "requires": ["op:copy", "op:patch", "op:rename", "op:delete"],
          "operations": [
            { "type": "copy", "path": "data/lang/text.txt", "source": "files/data/lang/text.txt", "size": 18230, "sha256": "aa" },
            { "type": "patch", "path": "data/strings.pak", "patch": "patches/data/strings.pak.xdelta",
              "sourceSize": 10, "sourceSha256": "bb", "targetSize": 12, "targetSha256": "cc" },
            { "type": "rename", "from": "bin/library.dll", "to": "bin/library_original.dll" },
            { "type": "delete", "path": "movies/intro.bik" }
          ]
        }
        """;

    [Fact]
    public void Round_trips_through_json_with_the_type_first()
    {
        var manifest = JsonSerializer.Deserialize(Example, PackageJsonContext.Default.PackageManifest)!;

        var json = JsonSerializer.Serialize(manifest, PackageJsonContext.Default.PackageManifest);
        var again = JsonSerializer.Deserialize(json, PackageJsonContext.Default.PackageManifest)!;

        again.Operations.Should().Equal(manifest.Operations);
        again.Requires.Should().Equal(manifest.Requires);
        using var document = JsonDocument.Parse(json);
        document.RootElement.GetProperty("operations").EnumerateArray().Select(operation => operation.EnumerateObject().First().Name)
            .Should().AllBe("type", "System.Text.Json readers look for the type first");
        document.RootElement.GetProperty("targets")[0].GetProperty("store").GetString().Should().Be("steam");

        var bare = new PackageManifest { Id = Guid.Empty, Title = "T", Version = "1", Operations = [new DeleteOperation("a")] };
        using var unset = JsonDocument.Parse(JsonSerializer.Serialize(bare, PackageJsonContext.Default.PackageManifest));
        unset.RootElement.EnumerateObject().Select(property => property.Name).Should()
            .NotContain(["requires", "generator", "createdAt", "thirdPartyNotices", "runtimeFiles"]);
    }

    [Fact]
    public void A_manifest_as_the_creator_writes_it_round_trips_byte_for_byte() => RoundTrips("manifest-single-version.json");

    [Fact]
    public void A_manifest_merged_for_several_versions_round_trips_byte_for_byte() => RoundTrips("manifest-merged.json");

    [Fact]
    public void A_manifest_with_custom_steps_round_trips_byte_for_byte() => RoundTrips("manifest-custom-steps.json",
        PackageCapabilities.ForOperation(PackageCapabilities.Custom), PackageCapabilities.WasiSandbox,
        PackageCapabilities.ForModule("ffmpeg", "9c1e4f0a7b3d5c2e8f6a1b4d7c0e3f5a9b2c6d8e1f4a7b0c3d5e8f1a2b4c6d7e"));

    [Fact]
    public void The_capabilities_of_a_package_name_its_declarations()
    {
        PackageOperation[] operations = [new RenameOperation("tool/list.dat", "tool/list_old.dat"), new DeleteOperation("a")];

        PackageCapabilities.Of(operations, declaresFiles: true, declaresFolders: true).Should()
            .Equal("op:delete", "op:rename", "runtime:files@1", "runtime:folders@1");
        PackageCapabilities.Of(operations).Should().Equal("op:delete", "op:rename");
        PackageCapabilities.Supported.Should().Contain([PackageCapabilities.RuntimeFiles, PackageCapabilities.RuntimeFolders]);
    }

    private static void RoundTrips(string fixture, params string[] laterCapabilities)
    {
        var written = File.ReadAllBytes(Path.Join(AppContext.BaseDirectory, "Packages", "Fixtures", fixture));

        var manifest = ManifestReader.Parse(written, PackageCapabilities.Supported.Union(laterCapabilities).ToHashSet());

        JsonSerializer.SerializeToUtf8Bytes(manifest, PackageJsonContext.Default.PackageManifest).Should().Equal(written);
    }
}
