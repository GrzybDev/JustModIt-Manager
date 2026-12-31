using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace JustModIt.Manager.Agent.Updates;

/// <summary>
/// Reads what a release says on GitHub. A package carries the notes it was packed with, a draft that is often rewritten once the
/// release is out.
/// </summary>
/// <param name="http">Names the app in its User-Agent, which GitHub asks for.</param>
/// <param name="repository">The repository that holds the app's releases.</param>
internal sealed partial class ReleaseNotesSource(HttpClient http, string repository)
{
    private static readonly TimeSpan TimeLimit = TimeSpan.FromSeconds(15);

    /// <summary>Reads the text of the release that holds a package.</summary>
    /// <param name="package">The package's file name, since the tags of a repository that several apps share differ per app.</param>
    /// <param name="cancellationToken">Stops the reading.</param>
    /// <returns>Markdown; null when the release has no text or GitHub does not tell.</returns>
    public async Task<string?> ReadAsync(string package, CancellationToken cancellationToken)
    {
        using var limited = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limited.CancelAfter(TimeLimit);
        try
        {
            var releases = await http.GetFromJsonAsync($"https://api.github.com/repos{new Uri(repository).AbsolutePath}/releases?per_page=10",
                ReleaseJson.Default.ReleaseArray, limited.Token).ConfigureAwait(false);
            var text = releases?.FirstOrDefault(release => release.Assets.Any(asset => asset.Name == package))?.Body;
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or JsonException
            || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return null;
        }
    }

    internal sealed record Release(string? Body, IReadOnlyList<Asset> Assets);

    internal sealed record Asset(string Name);

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
    [JsonSerializable(typeof(Release[]))]
    private sealed partial class ReleaseJson : JsonSerializerContext;
}
