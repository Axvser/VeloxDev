using System.Net;
using System.Text;
using System.Text.Json;
using VeloxDev.Testing;

namespace VeloxDev.Cli.Test;

[TestClass]
public class TemplatesCommandTests
{
    private const string Source = "https://fake/v3/index.json";

    [TestMethod]
    public void ParsesNuGetAndLocalMountEntries()
    {
        var entries = TemplateHive.ParseEntries(Listing);

        Assert.AreEqual(2, entries.Count);
        var mount = entries[0];
        Assert.AreEqual(@"E:\templates\VeloxDev.WPF.Templates\working", mount.Name);
        Assert.AreEqual(@"E:\templates\VeloxDev.WPF.Templates\working", mount.UninstallArgument);
        CollectionAssert.AreEqual(new[] { "wpf-v-node" }, mount.ShortNames.ToArray());

        var nuget = entries[1];
        Assert.AreEqual("VeloxDev.WPF.Templates", nuget.Name);
        Assert.AreEqual("VeloxDev.WPF.Templates", nuget.UninstallArgument);
    }

    [TestMethod]
    public void MapsALocalMountToItsPackage()
    {
        var entries = TemplateHive.ParseEntries(Listing);

        Assert.AreEqual("VeloxDev.WPF.Templates", TemplateHive.LocalPackageFor(entries[0])?.PackageId);
        Assert.IsNull(TemplateHive.LocalPackageFor(entries[1]));
    }

    [TestMethod]
    public void FindsPackagesByPlatformAndShortName()
    {
        Assert.AreEqual("VeloxDev.WPF.Templates", TemplatePackages.FindPlatform("wpf")?.PackageId);
        Assert.AreEqual("VeloxDev.Avalonia.Templates", TemplatePackages.FindShortName("ava-v-node")?.PackageId);
        Assert.IsNull(TemplatePackages.FindPlatform("unknown"));
    }

    [TestMethod]
    public async Task ListReportsInstalledLocalAndLatestVersions()
    {
        var hive = NewHive(("VeloxDev.WPF.Templates", "12.0.0"));
        try
        {
            var runner = new FakeRunner { Listing = Listing };
            using var http = new HttpClient(new StubHandler());
            var (exit, output, _) = await RunAsync(
                ["list", "--hive", hive, "--source", Source, "--json"], runner, http);

            Assert.AreEqual(0, exit);
            using var document = JsonDocument.Parse(output);
            var wpf = document.RootElement.GetProperty("packages").EnumerateArray()
                .Single(item => item.GetProperty("package").GetString() == "VeloxDev.WPF.Templates");
            Assert.AreEqual("12.0.0", wpf.GetProperty("installed").GetString());
            Assert.AreEqual("14.0.0", wpf.GetProperty("latestStable").GetString());
            Assert.AreEqual("local mount", wpf.GetProperty("status").GetString());
            Assert.AreEqual(1, wpf.GetProperty("localMounts").GetArrayLength());
        }
        finally
        {
            Delete(hive);
        }
    }

    [TestMethod]
    public async Task CheckFailsWhenALocalMountExists()
    {
        var hive = NewHive(("VeloxDev.WPF.Templates", "12.0.0"));
        try
        {
            var runner = new FakeRunner { Listing = Listing };
            using var http = new HttpClient(new StubHandler());
            var (exit, _, _) = await RunAsync(
                ["check", "--hive", hive, "--source", Source], runner, http);

            Assert.AreEqual(1, exit);
        }
        finally
        {
            Delete(hive);
        }
    }

    [TestMethod]
    public async Task InstallPlansCleanupBeforeTheNuGetInstall()
    {
        var hive = NewHive(("VeloxDev.WPF.Templates", "12.0.0"));
        try
        {
            var runner = new FakeRunner { Listing = Listing };
            using var http = new HttpClient(new StubHandler());
            var (exit, output, _) = await RunAsync(
                ["install", "--platform", "wpf", "--hive", hive, "--source", Source, "--dry-run", "--json"],
                runner, http);

            Assert.AreEqual(0, exit);
            using var document = JsonDocument.Parse(output);
            var actions = document.RootElement.GetProperty("actions").EnumerateArray().ToList();
            Assert.AreEqual(2, actions.Count);
            Assert.AreEqual("cleanup", actions[0].GetProperty("action").GetString());
            Assert.AreEqual("install", actions[1].GetProperty("action").GetString());
            Assert.AreEqual("14.0.0", actions[1].GetProperty("version").GetString());
            Assert.AreEqual(1, runner.Calls.Count); // 只有列 hive 的那一次
        }
        finally
        {
            Delete(hive);
        }
    }

    [TestMethod]
    public async Task InstallExecutesCleanupThenInstall()
    {
        var hive = NewHive(("VeloxDev.WPF.Templates", "12.0.0"));
        try
        {
            var runner = new FakeRunner { Listing = Listing };
            using var http = new HttpClient(new StubHandler());
            var (exit, _, _) = await RunAsync(
                ["install", "--platform", "wpf", "--hive", hive, "--source", Source, "--json"],
                runner, http);

            Assert.AreEqual(0, exit);
            Assert.AreEqual(3, runner.Calls.Count);
            StringAssert.Contains(runner.Calls[1], "uninstall");
            StringAssert.Contains(runner.Calls[1], @"E:\templates\VeloxDev.WPF.Templates\working");
            StringAssert.Contains(runner.Calls[2], "install VeloxDev.WPF.Templates::14.0.0");
            StringAssert.Contains(runner.Calls[2], "--force");
        }
        finally
        {
            Delete(hive);
        }
    }

    [TestMethod]
    public async Task UpdateSkipsTheInstallWhenTheVersionMatches()
    {
        var hive = NewHive(("VeloxDev.WPF.Templates", "14.0.0"));
        try
        {
            var runner = new FakeRunner();
            using var http = new HttpClient(new StubHandler());
            var (exit, output, _) = await RunAsync(
                ["update", "--platform", "wpf", "--hive", hive, "--source", Source, "--dry-run", "--json"],
                runner, http);

            Assert.AreEqual(0, exit);
            using var document = JsonDocument.Parse(output);
            var action = document.RootElement.GetProperty("actions").EnumerateArray().Single();
            Assert.AreEqual("skip", action.GetProperty("action").GetString());
        }
        finally
        {
            Delete(hive);
        }
    }

    [TestMethod]
    public async Task UninstallRemovesTheNuGetPackage()
    {
        var hive = NewHive(("VeloxDev.WPF.Templates", "14.0.0"));
        try
        {
            var runner = new FakeRunner();
            using var http = new HttpClient(new StubHandler());
            var (exit, _, _) = await RunAsync(
                ["uninstall", "--platform", "wpf", "--hive", hive, "--source", Source, "--json"],
                runner, http);

            Assert.AreEqual(0, exit);
            Assert.AreEqual(2, runner.Calls.Count);
            StringAssert.Contains(runner.Calls[1], "uninstall VeloxDev.WPF.Templates");
        }
        finally
        {
            Delete(hive);
        }
    }

    [TestMethod]
    public void UnknownPlatformIsAUsageError()
    {
        Assert.ThrowsExactly<CliUsageException>(() =>
            TemplatesOptions.Parse(["install", "--platform", "unknown"]));
    }

    private static async Task<(int Exit, string Output, string Error)> RunAsync(
        string[] arguments, IDotnetNewRunner runner, HttpClient http)
    {
        var oldOut = Console.Out;
        var oldError = Console.Error;
        var output = new StringWriter();
        var error = new StringWriter();
        Console.SetOut(output);
        Console.SetError(error);
        try
        {
            var exit = await TemplatesCommand.RunAsync(
                arguments, runner, http, CancellationToken.None);
            return (exit, output.ToString(), error.ToString());
        }
        finally
        {
            Console.SetOut(oldOut);
            Console.SetError(oldError);
        }
    }

    private static string NewHive(params (string Package, string Version)[] packages)
    {
        var hive = Path.Combine(TestPaths.Temp, $"veloxdev-templates-test-{Guid.NewGuid():N}");
        var directory = Path.Combine(hive, "packages");
        Directory.CreateDirectory(directory);
        foreach (var package in packages)
            File.WriteAllBytes(Path.Combine(directory, $"{package.Package}.{package.Version}.nupkg"), []);
        return hive;
    }

    private static void Delete(string hive)
    {
        try
        {
            if (Directory.Exists(hive)) Directory.Delete(hive, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private const string Listing = """
        Current items:
           E:\templates\VeloxDev.WPF.Templates\working
              Templates:
                 VeloxDev WPF Workflow Node View (wpf-v-node) C#
              Uninstall command:
                 dotnet new uninstall E:\templates\VeloxDev.WPF.Templates\working

           VeloxDev.WPF.Templates
              Version: 12.0.0
              Uninstall command:
                 dotnet new uninstall VeloxDev.WPF.Templates
        """;

    private sealed class FakeRunner : IDotnetNewRunner
    {
        public List<string> Calls { get; } = [];

        public string Listing { get; init; } = "";

        public Task<DotnetNewResult> RunAsync(
            IReadOnlyList<string> arguments, CancellationToken cancellationToken)
        {
            Calls.Add(string.Join(' ', arguments));
            var isListing = arguments.Count == 2 && arguments[0] == "new" && arguments[1] == "uninstall" ||
                arguments.Count == 4 && arguments[0] == "new" && arguments[1] == "uninstall" &&
                arguments[2] == "--debug:custom-hive";
            return Task.FromResult(new DotnetNewResult(0, isListing ? Listing : string.Empty, string.Empty));
        }
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/v3/index.json")
            {
                return Json("""
                    {"resources":[
                      {"@id":"https://fake/flat/","@type":"PackageBaseAddress/3.0.0"},
                      {"@id":"https://fake/reg/","@type":"RegistrationsBaseUrl/3.6.0"}
                    ]}
                    """);
            }

            if (path.StartsWith("/flat/", StringComparison.Ordinal) &&
                path.EndsWith("/index.json", StringComparison.Ordinal))
            {
                return Json("""{"versions":["12.0.0","14.0.0"]}""");
            }

            if (path.StartsWith("/reg/", StringComparison.Ordinal) &&
                path.EndsWith("/index.json", StringComparison.Ordinal))
            {
                return Json("""
                    {"items":[{"items":[
                      {"catalogEntry":{"version":"12.0.0","listed":true,"published":"2026-01-01T00:00:00Z"}},
                      {"catalogEntry":{"version":"14.0.0","listed":true,"published":"2026-02-01T00:00:00Z"}}
                    ]}]}
                    """);
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }

        private static Task<HttpResponseMessage> Json(string body)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            });
    }
}
