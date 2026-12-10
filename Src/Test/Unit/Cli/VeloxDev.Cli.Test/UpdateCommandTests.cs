using System.Net;
using System.Text;

namespace VeloxDev.Cli.Test;

[TestClass]
public class UpdateCommandTests
{
    private const string ServiceIndex = "https://fake/v3/index.json";
    private const string Flat = "https://fake/flat/";
    private const string Registration = "https://fake/reg/";

    [TestMethod]
    public async Task ListsStableVersionsAndMarksPrereleaseAndUnlisted()
    {
        var handler = new StubHandler(new Dictionary<string, (HttpStatusCode, string)>
        {
            [ServiceIndex] = (HttpStatusCode.OK, """
                {"resources":[
                  {"@id":"https://fake/flat/","@type":"PackageBaseAddress/3.0.0"},
                  {"@id":"https://fake/reg/","@type":"RegistrationsBaseUrl/3.6.0"}
                ]}
                """),
            [Flat + "veloxdev.cli/index.json"] = (HttpStatusCode.OK, """
                {"versions":["1.0.0","1.1.0","1.2.0","2.0.0-beta"]}
                """),
            [Registration + "veloxdev.cli/index.json"] = (HttpStatusCode.OK, """
                {"items":[{"items":[
                  {"catalogEntry":{"version":"1.0.0","listed":true,"published":"2026-01-01T00:00:00Z"}},
                  {"catalogEntry":{"version":"1.1.0","listed":true,"published":"2026-02-01T00:00:00Z"}},
                  {"catalogEntry":{"version":"1.2.0","listed":false,"published":"1900-01-01T00:00:00Z"}},
                  {"catalogEntry":{"version":"2.0.0-beta","listed":true,"published":"2026-03-01T00:00:00Z"}}
                ]}]}
                """),
        });

        var listing = await LoadAsync(handler);

        Assert.AreEqual("1.1.0", listing.LatestStable);
        Assert.AreEqual("2.0.0-beta", listing.LatestPrerelease);
        Assert.IsTrue(listing.UpToDate);
        var unlisted = listing.Versions.Single(row => row.Version == "1.2.0");
        Assert.IsFalse(unlisted.Listed);
        Assert.AreEqual(0, listing.Versions.Count(row => row.IsPrerelease));
        Assert.IsTrue(listing.Versions.Single(row => row.Version == "1.1.0").LatestStable);
    }

    [TestMethod]
    public async Task PrereleaseFlagIncludesThePreviewRows()
    {
        var listing = await LoadAsync(StandardHandler(), ["--list", "--prerelease"]);

        Assert.AreEqual("2.0.0-beta", listing.LatestPrerelease);
        Assert.IsTrue(listing.Versions.Any(row => row.Version == "2.0.0-beta"));
    }

    [TestMethod]
    public async Task DetectsAnAvailableUpdate()
    {
        var listing = await LoadAsync(StandardHandler(extraVersions: ["99.0.0"]));

        Assert.IsFalse(listing.UpToDate);
        Assert.AreEqual("99.0.0", listing.LatestStable);
    }

    [TestMethod]
    public async Task RegistrationFailureKeepsTheFlatContainerListing()
    {
        var handler = StandardHandler();
        handler.Routes[Registration + "veloxdev.cli/index.json"] =
            (HttpStatusCode.InternalServerError, "{}");

        var listing = await LoadAsync(handler);

        Assert.AreEqual("1.1.0", listing.LatestStable);
        Assert.IsTrue(listing.Warnings.Count > 0);
        Assert.IsTrue(listing.Versions.All(row => row.Listed == true));
    }

    [TestMethod]
    public async Task UnlistedHigherVersionIsNotTheLatest()
    {
        var handler = StandardHandler();
        handler.Routes[Flat + "veloxdev.cli/index.json"] = (HttpStatusCode.OK, """
            {"versions":["1.0.0","1.1.0","1.2.0"]}
            """);
        handler.Routes[Registration + "veloxdev.cli/index.json"] = (HttpStatusCode.OK, """
            {"items":[{"items":[
              {"catalogEntry":{"version":"1.0.0","listed":true,"published":"2026-01-01T00:00:00Z"}},
              {"catalogEntry":{"version":"1.1.0","listed":true,"published":"2026-02-01T00:00:00Z"}},
              {"catalogEntry":{"version":"1.2.0","listed":false,"published":"1900-01-01T00:00:00Z"}}
            ]}]}
            """);

        var listing = await LoadAsync(handler);

        Assert.AreEqual("1.1.0", listing.LatestStable);
        Assert.IsFalse(listing.Versions.Single(row => row.Version == "1.2.0").Latest);
    }

    [TestMethod]
    public async Task LimitsKeepTheLatestAndInstalledRows()
    {
        var handler = StandardHandler(extraVersions: ["99.0.0"]);
        var listing = await LoadAsync(handler, ["--list", "--limit", "1"]);

        Assert.IsTrue(listing.Versions.Any(row => row.Version == "99.0.0" && row.Latest));
        Assert.AreEqual(1, listing.Versions.Count);
    }

    private static async Task<UpdateListing> LoadAsync(StubHandler handler, string[]? arguments = null)
    {
        arguments ??= ["--list"];
        var options = UpdateOptions.Parse([.. arguments, "--source", ServiceIndex]);
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5) };
        return await UpdateCommand.LoadAsync(http, options, CancellationToken.None);
    }

    private static StubHandler StandardHandler(string[]? extraVersions = null)
    {
        var versions = new List<string> { "1.0.0", "1.1.0", "2.0.0-beta" };
        if (extraVersions is not null) versions.AddRange(extraVersions);
        var entries = versions.Select((version, index) =>
            $"{{\"catalogEntry\":{{\"version\":\"{version}\",\"listed\":true,\"published\":\"2026-01-{index + 1:00}T00:00:00Z\"}}}}");
        return new StubHandler(new Dictionary<string, (HttpStatusCode, string)>
        {
            [ServiceIndex] = (HttpStatusCode.OK, """
                {"resources":[
                  {"@id":"https://fake/flat/","@type":"PackageBaseAddress/3.0.0"},
                  {"@id":"https://fake/reg/","@type":"RegistrationsBaseUrl/3.6.0"}
                ]}
                """),
            [Flat + "veloxdev.cli/index.json"] = (HttpStatusCode.OK,
                "{\"versions\":[" + string.Join(",", versions.Select(version => $"\"{version}\"")) + "]}"),
            [Registration + "veloxdev.cli/index.json"] = (HttpStatusCode.OK,
                "{\"items\":[{\"items\":[" + string.Join(",", entries) + "]}]}"),
        });
    }

    private sealed class StubHandler(Dictionary<string, (HttpStatusCode Status, string Body)> routes)
        : HttpMessageHandler
    {
        public Dictionary<string, (HttpStatusCode Status, string Body)> Routes { get; } = routes;

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var key = request.RequestUri!.ToString();
            if (!Routes.TryGetValue(key, out var route))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)
                {
                    Content = new StringContent($"unexpected {key}", Encoding.UTF8, "text/plain"),
                });

            return Task.FromResult(new HttpResponseMessage(route.Status)
            {
                Content = new StringContent(route.Body, Encoding.UTF8, "application/json"),
            });
        }
    }
}
