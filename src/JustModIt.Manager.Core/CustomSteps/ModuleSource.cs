using System.IO.Compression;
using System.Security.Cryptography;
using JustModIt.Manager.Core.Catalog;
using JustModIt.Manager.Core.Downloads;
using JustModIt.Manager.Core.IO;

namespace JustModIt.Manager.Core.CustomSteps;

/// <summary>Hands out the app's own modules: each is downloaded when it is first needed and then kept.</summary>
/// <param name="storage">Downloads them; it carries no API key.</param>
/// <param name="address">The address their files lie under, with a slash at its end.</param>
/// <param name="directory">The custom steps' folder, <see cref="AppDataLocations.CustomStepsDirectory"/>.</param>
/// <param name="time">Tells a download that stalls.</param>
public sealed class ModuleSource(HttpClient storage, Uri address, string directory, TimeProvider time) : IDisposable
{
    private readonly string _directory = Path.Combine(directory, "modules");

    // A file that runs already cannot be replaced on Windows, so whoever comes second takes what the first one fetched.
    private readonly SemaphoreSlim _slot = new(1, 1);

    public void Dispose() => _slot.Dispose();

    /// <summary>Gives a module's file, whose bytes were just compared with its hash.</summary>
    /// <param name="module">One of <see cref="ModuleCatalogue"/>'s modules.</param>
    /// <param name="progress">Receives how far the download is; may be null.</param>
    /// <param name="cancellationToken">Cancels the wait and the download.</param>
    /// <returns>The file's full path.</returns>
    /// <exception cref="CatalogueException">The module could not be downloaded; nothing is left of it.</exception>
    public async Task<string> GetAsync(AppModule module, IProgress<DownloadProgress>? progress, CancellationToken cancellationToken)
    {
        var path = Path.Combine(_directory, module.Sha256);
        await _slot.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(path) || !FileHash.Matches(await FileHash.ComputeAsync(path, HashAlgorithmName.SHA256, null, cancellationToken)
                .ConfigureAwait(false), module.Sha256))
            {
                await AtomicFile.WriteAsync(path, (file, token) => DownloadAsync(module, file, progress, token), cancellationToken, time)
                    .ConfigureAwait(false);
            }

            return path;
        }
        finally
        {
            _slot.Release();
        }
    }

    private async ValueTask DownloadAsync(AppModule module, Stream file, IProgress<DownloadProgress>? progress, CancellationToken cancellationToken)
    {
        var operation = "GET " + module.FileName;
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(address, module.FileName));
        using var transfer = new StorageTransfer(operation, time, cancellationToken);
        using var response = await transfer.SendAsync(storage, request).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            var error = CatalogueErrors.ForStatus(response, operation, time);
            // Elsewhere this reason says that the site has no such project, while here the fault is the server's.
            throw error.Reason == CatalogueErrorReason.NotFound
                ? new CatalogueException(CatalogueErrorReason.InvalidResponse, error.Message, statusCode: error.StatusCode)
                : error;
        }

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long size = 0;
        try
        {
            var unpacked = new BrotliStream(await transfer.OpenBodyAsync(response).ConfigureAwait(false), CompressionMode.Decompress);
            await using (unpacked.ConfigureAwait(false))
            {
                await transfer.CopyAsync(unpacked, file, chunk =>
                {
                    hash.AppendData(chunk.Span);
                    size += chunk.Length;
                    if (size > module.Size)
                    {
                        throw new InvalidDataException("It unpacks to more than the module.");
                    }

                    progress?.Report(new DownloadProgress(size * module.DownloadSize / module.Size, module.DownloadSize));
                }).ConfigureAwait(false);
            }

            if (!FileHash.Matches(Convert.ToHexString(hash.GetHashAndReset()), module.Sha256))
            {
                throw new InvalidDataException("Its SHA-256 does not match.");
            }
        }
        // The decoder tells damaged data by either.
        catch (Exception exception) when (exception is InvalidDataException or InvalidOperationException)
        {
            throw new CatalogueException(CatalogueErrorReason.CorruptDownload, $"{operation} delivered a damaged file.", exception);
        }
    }
}
