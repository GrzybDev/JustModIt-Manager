using System.Text.Json;
using JustModIt.Manager.Core.Catalog;
using JustModIt.Manager.Core.Games;
using JustModIt.Manager.Core.Packages;
using static JustModIt.Manager.Core.Tests.TestSupport.TestProjects;

namespace JustModIt.Manager.Core.Tests.Catalog;

public sealed class ReleaseFeaturesTests
{
    [Fact]
    public void Reads_a_release_s_add_ons_with_their_files_and_the_files_they_copy()
    {
        var release = Read("""
            {
              "uuid": "22222222-0000-4000-8000-000000000002",
              "files": [{"uuid": "33333333-0000-4000-8000-000000000001", "name": "", "feature_uuid": null, "copied_from": null,
                "download_filename": "example-v2.zip", "size": 10, "status": "ready"}],
              "features": [{
                "uuid": "77777777-0000-4000-8000-000000000001", "key": "voices", "name": "Voices", "description": "Spoken lines.",
                "position": 0, "is_default": true, "group": "",
                "files": [{"uuid": "33333333-0000-4000-8000-000000000002", "name": "",
                  "feature_uuid": "77777777-0000-4000-8000-000000000001", "copied_from": "33333333-0000-4000-8000-000000000009",
                  "requires_manager": true, "download_filename": "example-v2-voices.examplemod", "size": 20, "status": "ready"}]
              }]
            }
            """);

        release.Files.Should().ContainSingle().Which.Should().Match<ReleaseFile>(file => file.FeatureUuid == null && file.CopiedFrom == null);
        var feature = release.Features.Should().ContainSingle().Which;
        feature.Should().BeEquivalentTo(new { Key = "voices", Name = "Voices", Description = "Spoken lines.", IsDefault = true, Group = "" });
        feature.Files.Should().ContainSingle().Which.Should().BeEquivalentTo(new
        {
            FeatureUuid = (Guid?)Guid.Parse("77777777-0000-4000-8000-000000000001"),
            CopiedFrom = (Guid?)Guid.Parse("33333333-0000-4000-8000-000000000009"),
            Format = (PackageFormat?)PackageFormat.Manifest,
        });
    }

    [Fact]
    public void Reads_what_a_file_replaces_and_goes_without_it()
    {
        var release = Read("""
            {
              "uuid": "22222222-0000-4000-8000-000000000002",
              "files": [
                {"uuid": "33333333-0000-4000-8000-000000000001", "name": "",
                  "replaces": ["33333333-0000-4000-8000-000000000008", "33333333-0000-4000-8000-000000000009"]},
                {"uuid": "33333333-0000-4000-8000-000000000002", "name": "", "replaces": null},
                {"uuid": "33333333-0000-4000-8000-000000000003", "name": ""}
              ]
            }
            """);

        release.Files[0].Replaces.Should().Equal(Guid.Parse("33333333-0000-4000-8000-000000000008"), Guid.Parse("33333333-0000-4000-8000-000000000009"));
        release.Files.Skip(1).Should().AllSatisfy(file => file.Replaces.Should().BeEmpty());
    }

    [Fact]
    public void Reads_a_file_s_layout_and_downloads_the_shared_object_it_names()
    {
        var file = Read("""
            {
              "uuid": "22222222-0000-4000-8000-000000000002",
              "files": [{"uuid": "33333333-0000-4000-8000-000000000001", "name": "", "size": null, "sha256": "", "layout": {
                "folders": [{"package": "Ember Isles_Data", "game": "EmberIsles_Data"}], "object_size": 1200100, "object_sha256": "abc"}}]
            }
            """).Files.Single();

        file.Layout!.Folders.Should().Equal(new FolderRename("Ember Isles_Data", "EmberIsles_Data"));
        file.Layout.ObjectSha256.Should().Be("abc");
        file.DownloadSize.Should().Be(1200100);
    }

    [Fact]
    public void Reads_what_making_a_package_s_files_takes_and_an_older_site_says_nothing()
    {
        var files = Read("""
            {
              "uuid": "22222222-0000-4000-8000-000000000002",
              "files": [
                {"uuid": "33333333-0000-4000-8000-000000000001", "name": "", "custom_steps": {"files": 4, "cpu_seconds": 1096, "longest_seconds": 11,
                  "modules": [{"id": "ffmpeg", "sha256": "00ff"}]}},
                {"uuid": "33333333-0000-4000-8000-000000000002", "name": "", "custom_steps": null},
                {"uuid": "33333333-0000-4000-8000-000000000003", "name": ""}
              ]
            }
            """).Files;

        files.Select(file => file.CustomSteps).Should().Equal(new CustomStepsSummary(4, 1096, 11), null, null);
    }

    [Fact]
    public void A_system_that_cannot_make_files_plans_without_the_add_ons_that_need_it_and_not_at_all_when_the_base_does()
    {
        var steps = new CustomStepsSummary(1, 60, 60);
        var release = Release(ReleaseOne, 1, File(FileOne, "")) with
        {
            Features =
            [
                Feature("films", "Films", files: AddOn(VoiceFile) with { CustomSteps = steps }),
                Feature("signs", "Signs", files: AddOn(FileTwo)),
            ],
        };
        var withBase = release with { Files = [File(FileOne, "") with { CustomSteps = steps }] };
        var variants = release with { Files = [File(FileOne, "Subtitles") with { CustomSteps = steps }, File(FileTwo, "Voices") with { CustomSteps = steps }], Features = [] };
        ReleasePlan? Plan(Release release, bool cannot) => ReleaseSelector.Select(Page(release: release), Game, OperatingSystemKind.Windows)
            .Plan(FeatureChoices.None with { CannotMakeFiles = cannot });

        Plan(release, cannot: true)!.FeatureKeys.Should().Equal("signs");
        Plan(release, cannot: false)!.FeatureKeys.Should().Equal("films", "signs");
        Plan(withBase, cannot: true).Should().BeNull();
        Plan(withBase, cannot: false).Should().NotBeNull();
        Plan(variants, cannot: true).Should().BeNull("a release from before add-ons has no base");
        Plan(variants, cannot: false).Should().NotBeNull();
    }

    [Theory]
    [InlineData("""{"uuid": "22222222-0000-4000-8000-000000000002"}""", null)]
    [InlineData("""{"uuid": "22222222-0000-4000-8000-000000000002", "features": null}""", null)]
    [InlineData("""{"uuid": "22222222-0000-4000-8000-000000000002", "features": []}""", 0)]
    public void Tells_a_backend_that_does_not_say_from_a_release_without_add_ons(string json, int? count)
    {
        (Read(json).Features?.Count).Should().Be(count);
    }

    private static Release Read(string json) => JsonSerializer.Deserialize(json, CatalogueJsonContext.Default.Release)!;
}
