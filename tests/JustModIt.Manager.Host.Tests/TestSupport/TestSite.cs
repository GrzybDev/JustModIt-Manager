using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using JustModIt.Manager.Agent;
using JustModIt.Manager.Core;
using JustModIt.Manager.Core.Catalog;
using JustModIt.Manager.Core.CustomSteps;
using JustModIt.Manager.Core.Games;
using Microsoft.Extensions.DependencyInjection;

namespace JustModIt.Manager.Host.Tests.TestSupport;

/// <summary>A site with one project for one game, its storage and the address of the app's own modules, in place of the network.</summary>
/// <param name="game">The game.</param>
/// <param name="module">The unpacked FFmpeg module.</param>
internal sealed class TestSite(GameKey game, string module) : HttpMessageHandler
{
    private readonly ConcurrentQueue<string> _requests = new();
    private (int Version, Guid Release, Guid File, string Package) _release;

    public ProjectLocator Project { get; } = new("lantern-isle", "paper-moth", Guid.NewGuid());

    /// <summary>The name of each file that was fetched, a package's being its version.</summary>
    public IEnumerable<string> Fetched => _requests;

    /// <summary>Has the agent's clients talk to this site.</summary>
    /// <param name="services">The agent's services.</param>
    /// <param name="options">The agent's options.</param>
    public void Connect(IServiceCollection services, AgentOptions options)
    {
        services.AddSingleton(new CatalogueApiClient(options.Api, TimeProvider.System, connection: this));
        services.AddKeyedSingleton("storage", CatalogueHttp.CreateStorageClient(options.Api, connection: this));
    }

    /// <summary>Makes a package the project's public release.</summary>
    /// <param name="package">The package's file.</param>
    public void Publish(string package) => _release = (_release.Version + 1, Guid.NewGuid(), Guid.NewGuid(), package);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        if (path.EndsWith(".wasm.br", StringComparison.Ordinal))
        {
            _requests.Enqueue("module");
            var packed = new MemoryStream();
            await using (var brotli = new BrotliStream(packed, CompressionLevel.Fastest, leaveOpen: true))
            {
                await brotli.WriteAsync(await File.ReadAllBytesAsync(module, cancellationToken), cancellationToken);
            }

            return Answer(new ByteArrayContent(packed.ToArray()));
        }

        if (path == "/package")
        {
            _requests.Enqueue($"release {_release.Version}");
            return Answer(new ByteArrayContent(await File.ReadAllBytesAsync(_release.Package, cancellationToken)));
        }

        return path.EndsWith("/download/", StringComparison.Ordinal)
            ? Answer(JsonContent.Create(new { download_url = "https://storage.example.com/package" }))
            : Answer(JsonContent.Create(new
            {
                uuid = Project.ProjectUuid,
                slug = "lantern-isle",
                name = "Lantern Isle",
                game = new { uuid = Guid.Empty, slug = Project.GameSlug, name = "Lantern Isle" },
                team = new { uuid = Guid.Empty, slug = Project.TeamSlug, name = "Paper Moth" },
                status = new { uuid = Guid.Empty, name = "Completed", is_completed = true },
                storefront_links = new[] { new { uuid = Guid.Empty, platform = new { uuid = Guid.Empty, name = "GOG", provider = game.Store.Value }, additional_data = new { gog_id = game.StoreGameId } } },
                releases = new[]
                {
                    new
                    {
                        uuid = _release.Release, version = _release.Version, name = $"v{_release.Version}", is_public = true,
                        files = new[]
                        {
                            new
                            {
                                uuid = _release.File, name = "Lantern Isle", requires_manager = true, status = "ready", download_filename = "package" + ProductConfiguration.PackageExtension,
                                size = new FileInfo(_release.Package).Length,
                            },
                        },
                    },
                },
            }));

        HttpResponseMessage Answer(HttpContent content) => new(HttpStatusCode.OK) { Content = content, RequestMessage = request };
    }
}
