using System.Buffers;
using JustModIt.Manager.Core.Catalog;

namespace JustModIt.Manager.Core.Downloads;

/// <summary>
/// One download from a storage, which ends once nothing came for a while. Only failures on the network's side become
/// catalogue errors; an <see cref="IOException"/> of the local disk stays what it is.
/// </summary>
internal sealed class StorageTransfer : IDisposable
{
    private const int BufferSize = 128 * 1024;

    /// <summary>How long a download may go without receiving a byte; it has no total timeout, since lines differ.</summary>
    private static readonly TimeSpan StallTimeout = TimeSpan.FromMinutes(1);

    private readonly string _operation;
    private readonly CancellationToken _cancellationToken;
    private readonly CancellationTokenSource _stall;
    private readonly CancellationTokenSource _watched;

    /// <summary>Starts watching for a stall.</summary>
    /// <param name="operation">The request as the logs name it.</param>
    /// <param name="time">The clock that tells a stall.</param>
    /// <param name="cancellationToken">Cancels the download.</param>
    public StorageTransfer(string operation, TimeProvider time, CancellationToken cancellationToken)
    {
        _operation = operation;
        _cancellationToken = cancellationToken;
        _stall = new CancellationTokenSource(StallTimeout, time);
        _watched = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _stall.Token);
    }

    public void Dispose()
    {
        _watched.Dispose();
        _stall.Dispose();
    }

    /// <summary>Sends the request and waits for the start of the answer.</summary>
    /// <param name="storage">The storage's client.</param>
    /// <param name="request">The request.</param>
    public Task<HttpResponseMessage> SendAsync(HttpClient storage, HttpRequestMessage request) =>
        ReceiveAsync(() => storage.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, _watched.Token));

    /// <summary>Opens the answer's body.</summary>
    /// <param name="response">The answer.</param>
    public Task<Stream> OpenBodyAsync(HttpResponseMessage response) => ReceiveAsync(() => response.Content.ReadAsStreamAsync(_watched.Token));

    /// <summary>Writes the whole body to a file.</summary>
    /// <param name="body">The answer's body, or what unpacks it.</param>
    /// <param name="file">The file.</param>
    /// <param name="written">Hears of each chunk once it is written.</param>
    public async Task CopyAsync(Stream body, Stream file, Action<ReadOnlyMemory<byte>> written)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            while (await ReceiveAsync(() => body.ReadAsync(buffer.AsMemory(0, BufferSize), _watched.Token).AsTask()).ConfigureAwait(false) is > 0 and var read)
            {
                _stall.CancelAfter(StallTimeout);
                await file.WriteAsync(buffer.AsMemory(0, read), _cancellationToken).ConfigureAwait(false);
                written(buffer.AsMemory(0, read));
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private async Task<T> ReceiveAsync<T>(Func<Task<T>> start)
    {
        try
        {
            return await start().ConfigureAwait(false);
        }
        catch (OperationCanceledException exception) when (_stall.IsCancellationRequested && !_cancellationToken.IsCancellationRequested)
        {
            throw new CatalogueException(CatalogueErrorReason.Timeout, $"{_operation} received nothing for {StallTimeout.TotalSeconds} s.", exception);
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException
            && CatalogueErrors.ForTransport(exception, _operation, _cancellationToken) is { } error)
        {
            throw error;
        }
    }
}
