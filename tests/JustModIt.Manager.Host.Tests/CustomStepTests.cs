using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using JustModIt.Manager.Core.CustomSteps;
using JustModIt.Manager.Core.Jobs;
using JustModIt.Manager.Host.Tests.TestSupport;
using JustModIt.Manager.Platform.Windows;
using JustModIt.Manager.Tests;
using Microsoft.Extensions.DependencyInjection;

namespace JustModIt.Manager.Host.Tests;

/// <summary>Custom steps through everything an app is composed of, the step runner in the system's own sandbox included.</summary>
[Collection(nameof(CustomStepTests))]
public sealed class CustomStepTests : IDisposable
{
    private const string Film = "Movies/intro.mp4";

    /// <summary>An invented app of these tests, whose files lie beside them.</summary>
    internal static readonly HostEnvironment App = HostEnvironment.Create(ProductConfiguration.Settings with { IsDevelopmentBuild = true },
        new InstallLocation(Environment.ProcessPath!, AppContext.BaseDirectory, IsInstalled: false));

    public void Dispose() => DeleteSandbox();

    /// <summary>Removes what the sandbox leaves on Windows.</summary>
    internal static void DeleteSandbox()
    {
        if (OperatingSystem.IsWindows())
        {
            AppContainerSandbox.DeleteProfile(App.Identity.InstanceName);
        }
    }

    /// <summary>Skips a test where the runner was not built or the system has no sandbox for it.</summary>
    /// <param name="runner">The app's runner.</param>
    internal static void SkipWithoutRunner(IModuleRunner runner)
    {
        Assert.SkipUnless(File.Exists(Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "steprunner.exe" : "steprunner")),
            "The step runner was not built.");
        Assert.SkipUnless(runner.IsAvailable, "This kernel has no Landlock.");
    }

    [Fact]
    public async Task A_package_with_a_custom_step_installs_through_the_agent_and_its_uninstall_leaves_the_game_as_it_was()
    {
        await using var agent = await ComposedAgent.CreateAsync(App);
        SkipWithoutRunner(agent.Services.GetRequiredService<IModuleRunner>());
        var game = await agent.AddGameAsync((Film, "the film"u8.ToArray()));
        var package = Path.Combine(agent.Folder, "package.examplemod");
        var sha256 = Convert.ToHexStringLower(SHA256.HashData(TestModules.Tool));
        await using (var archive = await ZipFile.OpenAsync(package, ZipArchiveMode.Create, TestContext.Current.CancellationToken))
        {
            Write(archive, "files/modules/tool.wasm", TestModules.Tool);
            Write(archive, "files/ending.txt", ", the end"u8.ToArray());
            Write(archive, "manifest.json", Encoding.UTF8.GetBytes($$"""
                {
                  "formatVersion": 1, "id": "0b8f0f0e-52f6-4a7e-9f0a-6f7a3b1c2d10", "title": "Example package", "version": "1.0",
                  "requires": ["op:custom", "sandbox:wasi@1"],
                  "thirdPartyNotices": [{ "name": "Example Tool", "license": "MIT", "sourceUrl": "https://code.example.com/tool" }],
                  "modules": [{ "id": "tool", "sha256": "{{sha256}}", "source": "files/modules/tool.wasm", "size": {{TestModules.Tool.Length}}, "notice": "Example Tool" }],
                  "operations": [{
                    "type": "custom", "inputs": { "film": "{{Film}}" }, "payloads": { "ending": "files/ending.txt" }, "outputs": { "film": "{{Film}}" },
                    "runs": [{ "module": "tool", "args": ["join", "{out:film}", "{in:film}", "{pkg:ending}"] }],
                    "results": [{ "inputs": { "film": {{ContentOf("the film")}} }, "outputs": { "film": {{ContentOf("the film, the end")}} },
                                  "measured": { "cpuSeconds": 1, "memoryBytes": 131072, "temporaryBytes": 0 } }]
                  }]
                }
                """));
        }

        var installed = await agent.RunAsync(new TestInstallJobRequest(game.Key, game.Name, [package]));
        installed.Failure.Should().BeNull();
        File.ReadAllText(Path.Combine(game.InstallDirectory, Film)).Should().Be("the film, the end");

        var uninstalled = await agent.RunAsync(new UninstallJobRequest(installed.Installed!));
        uninstalled.Failure.Should().BeNull();
        File.ReadAllText(Path.Combine(game.InstallDirectory, Film)).Should().Be("the film");
    }

    private static void Write(ZipArchive archive, string name, byte[] content)
    {
        using var entry = archive.CreateEntry(name).Open();
        entry.Write(content);
    }

    private static string ContentOf(string text) =>
        $$"""{ "size": {{Encoding.UTF8.GetByteCount(text)}}, "sha256": "{{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))}}" }""";
}
