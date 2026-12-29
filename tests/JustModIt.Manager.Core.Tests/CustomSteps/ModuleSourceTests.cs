using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using JustModIt.Manager.Core.Catalog;
using JustModIt.Manager.Core.CustomSteps;
using JustModIt.Manager.Core.Downloads;
using JustModIt.Manager.Core.Jobs;
using JustModIt.Manager.Core.Tests.Catalog.TestSupport;
using JustModIt.Manager.Core.Tests.Downloads.TestSupport;
using JustModIt.Manager.Core.Tests.TestSupport;

namespace JustModIt.Manager.Core.Tests.CustomSteps;

public sealed class ModuleSourceTests : IDisposable
{
    private static readonly byte[] Content = FakeStorage.Bytes(300 * 1024);
    private static readonly byte[] Packed = Pack(Content);
    private static readonly AppModule Module = new("film-tool", "1.2.0-1", Convert.ToHexStringLower(SHA256.HashData(Content)), Content.Length, Packed.Length);

    private readonly TempDirectory _temp = new();
    private readonly FakeStorage _storage = new(Packed);
    private readonly HttpClient _client;
    private readonly ModuleSource _source;

    public ModuleSourceTests()
    {
        _client = CatalogueHttp.CreateStorageClient(CatalogueFixtures.Options(), _storage);
        _source = new ModuleSource(_client, new Uri("https://modules.example.com/files/"), _temp.Path, TimeProvider.System);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _source.Dispose();
        _client.Dispose();
        _temp.Dispose();
    }

    [Fact]
    public async Task A_module_is_downloaded_once_and_then_serves_without_a_network()
    {
        var reports = new List<DownloadProgress>();

        // The window and a job may ask at the same time.
        var paths = await Task.WhenAll(_source.GetAsync(Module, new InlineProgress<DownloadProgress>(reports.Add), Token),
            _source.GetAsync(Module, null, Token));
        _storage.Next(() => throw new HttpRequestException("The network is unreachable."));
        var offline = await _source.GetAsync(Module, null, Token);

        paths.Append(offline).Should().AllBe(_temp.Combine(Path.Combine("modules", Module.Sha256)));
        (await File.ReadAllBytesAsync(offline, Token)).Should().Equal(Content);
        _storage.Requests.Should().ContainSingle().Which.Uri.Should().Be("https://modules.example.com/files/film-tool-1.2.0-1.wasm.br");
        reports.Should().HaveCountGreaterThan(1).And.OnlyHaveUniqueItems();
        reports[^1].Should().Be(new DownloadProgress(Packed.Length, Packed.Length));
    }

    [Fact]
    public async Task A_kept_module_that_changed_is_fetched_again()
    {
        var path = await _source.GetAsync(Module, null, Token);
        await File.WriteAllBytesAsync(path, FakeStorage.Bytes(Content.Length - 1), Token);

        await _source.GetAsync(Module, null, Token);

        (await File.ReadAllBytesAsync(path, Token)).Should().Equal(Content);
    }

    [Theory]
    [InlineData("other bytes", JobFailureReason.DownloadCorrupt)]
    [InlineData("more bytes", JobFailureReason.DownloadCorrupt)]
    [InlineData("not packed", JobFailureReason.DownloadCorrupt)]
    [InlineData("cut short", JobFailureReason.DownloadCorrupt)]
    [InlineData("dropped", JobFailureReason.Offline)]
    [InlineData("not there", JobFailureReason.ServerError)]
    public async Task A_module_that_does_not_arrive_whole_leaves_nothing_and_says_why(string fault, JobFailureReason reason)
    {
        _storage.Store(fault switch
        {
            "other bytes" => Pack([.. Content.Reverse()]),
            "more bytes" => Pack([.. Content, .. Content]),
            "not packed" => Content,
            "cut short" => Packed[..^100],
            _ => Packed,
        });
        _storage.DropAfter = fault == "dropped" ? Packed.Length / 2 : null;
        _storage.Next(() => fault == "not there" ? new HttpResponseMessage(HttpStatusCode.NotFound) : null);

        var progress = new InlineProgress<DownloadProgress>(told => told.BytesReceived.Should().BeLessThanOrEqualTo(Packed.Length, "a file that unpacks to more is not written on"));
        var failure = (await FluentActions.Awaiting(() => _source.GetAsync(Module, progress, Token)).Should().ThrowAsync<CatalogueException>()).Which;

        JobFailures.From(failure).Reason.Should().Be(reason);
        _temp.Files().Should().BeEmpty();
        _storage.Store(Packed);
        (await File.ReadAllBytesAsync(await _source.GetAsync(Module, null, Token), Token)).Should().Equal(Content, "the next try starts anew");
    }

    private static byte[] Pack(byte[] content)
    {
        using var packed = new MemoryStream();
        using (var stream = new BrotliStream(packed, CompressionLevel.Optimal))
        {
            stream.Write(content);
        }

        return packed.ToArray();
    }
}
