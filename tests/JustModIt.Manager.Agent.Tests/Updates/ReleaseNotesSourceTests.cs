using System.Net;
using JustModIt.Manager.Agent.Tests.TestSupport;
using JustModIt.Manager.Agent.Updates;

namespace JustModIt.Manager.Agent.Tests.Updates;

public sealed class ReleaseNotesSourceTests
{
    private const string Releases = """
        [
          {"name": "v1.1.0", "body": "## Another app", "assets": [{"name": "OtherApp-1.1.0-full.nupkg", "size": 5}]},
          {"name": "v1.1.0", "body": "## What's new", "draft": false, "assets": [{"name": "checksums.txt"}, {"name": "ExampleApp-1.1.0-full.nupkg"}]},
          {"name": "v1.0.0", "body": null, "assets": [{"name": "ExampleApp-1.0.0-full.nupkg"}]}
        ]
        """;

    [Fact]
    public async Task A_release_is_told_by_its_package_among_those_of_other_apps()
    {
        var github = new GitHub(HttpStatusCode.OK, Releases);
        using var http = new HttpClient(github);
        var source = new ReleaseNotesSource(http, "https://github.com/example/apps");

        (await source.ReadAsync("ExampleApp-1.1.0-full.nupkg", AgentHarness.Token)).Should().Be("## What's new");
        (await source.ReadAsync("ExampleApp-1.0.0-full.nupkg", AgentHarness.Token)).Should().BeNull("the release has no text");
        (await source.ReadAsync("ExampleApp-0.9.0-full.nupkg", AgentHarness.Token)).Should().BeNull();
        github.Asked.Should().Be("https://api.github.com/repos/example/apps/releases?per_page=10");
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, """{"message": "API rate limit exceeded"}""")]
    [InlineData(HttpStatusCode.OK, "<html>a page of a sign-in network</html>")]
    public async Task An_answer_that_is_not_the_releases_tells_nothing(HttpStatusCode status, string body)
    {
        using var http = new HttpClient(new GitHub(status, body));

        (await new ReleaseNotesSource(http, "https://github.com/example/apps").ReadAsync("ExampleApp-1.1.0-full.nupkg", AgentHarness.Token)).Should().BeNull();
    }

    private sealed class GitHub(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public string? Asked { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Asked = request.RequestUri!.AbsoluteUri;
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
        }
    }
}
