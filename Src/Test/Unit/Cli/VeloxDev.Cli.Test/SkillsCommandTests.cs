using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using VeloxDev.Testing;

namespace VeloxDev.Cli.Test;

[TestClass]
public class SkillsCommandTests
{
    private const string RepoMetadata = "https://api.github.com/repos/owner/repo";
    private const string TreeUrl = "https://api.github.com/repos/owner/repo/git/trees/main?recursive=1";
    private const string RawRoot = "https://raw.githubusercontent.com/owner/repo/main/";

    [TestMethod]
    public async Task InstallsTheSkillsTreeAndWritesAManifest()
    {
        var destination = NewDestination();
        try
        {
            var result = await InstallAsync(destination);

            Assert.IsFalse(result.UpToDate);
            CollectionAssert.AreEqual(
                new[] { "one", "two" }, result.Skills.ToArray());
            CollectionAssert.AreEquivalent(
                new[]
                {
                    "one/SKILL.md",
                    "one/references/a.md",
                    "one/nested/SKILL.md",
                    "two/SKILL.md",
                },
                result.Files.Written.ToArray());
            Assert.AreEqual("# one", File.ReadAllText(Path.Combine(destination, "one", "SKILL.md")));
            Assert.IsTrue(File.Exists(Path.Combine(destination, SkillsInstaller.ManifestName)));

            using var manifest = JsonDocument.Parse(
                File.ReadAllBytes(Path.Combine(destination, SkillsInstaller.ManifestName)));
            Assert.AreEqual("owner/repo", manifest.RootElement.GetProperty("repo").GetString());
            Assert.AreEqual("main", manifest.RootElement.GetProperty("ref").GetString());
            Assert.AreEqual("treesha", manifest.RootElement.GetProperty("tree").GetString());
        }
        finally
        {
            Delete(destination);
        }
    }

    [TestMethod]
    public async Task ASecondRunIsUpToDate()
    {
        var destination = NewDestination();
        try
        {
            await InstallAsync(destination);
            var result = await InstallAsync(destination);

            Assert.IsTrue(result.UpToDate);
            Assert.AreEqual(0, result.Files.Written.Count);
            Assert.AreEqual(4, result.Files.Unchanged.Count);
        }
        finally
        {
            Delete(destination);
        }
    }

    [TestMethod]
    public async Task RemovesFilesThatLeftTheRemoteTree()
    {
        var destination = NewDestination();
        try
        {
            await InstallAsync(destination);
            var result = await InstallAsync(destination, removeSkill: "two");

            CollectionAssert.AreEqual(new[] { "two/SKILL.md" }, result.Files.Removed.ToArray());
            Assert.IsFalse(File.Exists(Path.Combine(destination, "two", "SKILL.md")));
        }
        finally
        {
            Delete(destination);
        }
    }

    [TestMethod]
    public async Task NoCleanKeepsStaleFiles()
    {
        var destination = NewDestination();
        try
        {
            await InstallAsync(destination);
            var result = await InstallAsync(destination, removeSkill: "two", noClean: true);

            CollectionAssert.AreEqual(new[] { "two/SKILL.md" }, result.Files.Stale.ToArray());
            Assert.IsTrue(File.Exists(Path.Combine(destination, "two", "SKILL.md")));
        }
        finally
        {
            Delete(destination);
        }
    }

    [TestMethod]
    public async Task CheckModeWritesNothingAndReportsPendingChanges()
    {
        var destination = NewDestination();
        try
        {
            await InstallAsync(destination);
            File.AppendAllText(Path.Combine(destination, "one", "SKILL.md"), "dirty");

            var result = await InstallAsync(destination, command: "check");

            Assert.IsTrue(result.Check);
            Assert.IsFalse(result.UpToDate);
            Assert.IsTrue(result.Files.Written.Contains("one/SKILL.md"));
        }
        finally
        {
            Delete(destination);
        }
    }

    [TestMethod]
    public async Task BundledInstallRunsWithoutAnHttpClient()
    {
        var destination = NewDestination();
        try
        {
            var options = SkillsOptions.Parse(["install", "--dest", destination]);
            Assert.IsFalse(options.UsesGitHub);

            var result = await new SkillsInstaller(null, options).RunAsync(CancellationToken.None);

            Assert.AreEqual("embedded", result.Source);
            Assert.IsTrue(result.Skills.Count > 0);
            Assert.IsTrue(result.Files.Written.Count > 0);
            foreach (var skill in result.Skills)
                Assert.IsTrue(File.Exists(Path.Combine(destination, skill, "SKILL.md")));

            var check = await new SkillsInstaller(
                null, SkillsOptions.Parse(["check", "--dest", destination])).RunAsync(CancellationToken.None);
            Assert.IsTrue(check.UpToDate);
            Assert.AreEqual(0, check.Files.Written.Count);
        }
        finally
        {
            Delete(destination);
        }
    }

    [TestMethod]
    public void ExplicitRepositorySelectsGitHub()
    {
        Assert.IsTrue(SkillsOptions.Parse(["install", "--dest", "x", "--repo", "owner/repo"]).UsesGitHub);
        Assert.IsTrue(SkillsOptions.Parse(["install", "--dest", "x", "--ref", "main"]).UsesGitHub);
        Assert.IsTrue(SkillsOptions.Parse(["install", "--dest", "x", "--subdir", "skills"]).UsesGitHub);
        Assert.IsFalse(SkillsOptions.Parse(["install", "--dest", "x"]).UsesGitHub);
    }

    [TestMethod]
    public void RejectsUnsafeRemotePaths()
    {
        var exception = Assert.ThrowsExactly<SkillsException>(() =>
            GitHubSkillsClient.ValidateRel("../escape.md"));

        Assert.AreEqual("validation", exception.Kind);
    }

    [TestMethod]
    public async Task InvalidManifestIsReportedByName()
    {
        var destination = NewDestination();
        try
        {
            Directory.CreateDirectory(destination);
            File.WriteAllText(Path.Combine(destination, SkillsInstaller.ManifestName), "{}");

            var exception = await Assert.ThrowsExactlyAsync<SkillsException>(() => InstallAsync(destination));
            StringAssert.Contains(exception.Message, SkillsInstaller.ManifestName);
        }
        finally
        {
            Delete(destination);
        }
    }

    [TestMethod]
    public void ExtractSkillsReadsOnlyTheSkillsSubdirectory()
    {
        var archive = Path.Combine(TestPaths.Temp, $"veloxdev-skills-{Guid.NewGuid():N}.tar.gz");
        try
        {
            using (var file = File.Create(archive))
            using (var gzip = new GZipStream(file, CompressionLevel.Fastest))
            using (var writer = new TarWriter(gzip, TarEntryFormat.Pax, leaveOpen: false))
            {
                AddFile(writer, "repo-abcdef1/skills/one/SKILL.md", "# one");
                AddFile(writer, "repo-abcdef1/skills/one/references/a.md", "a");
                AddFile(writer, "repo-abcdef1/README.md", "ignored");
            }

            var (files, commit) = GitHubSkillsClient.ExtractSkills(archive, "skills");

            CollectionAssert.AreEquivalent(new[] { "one/SKILL.md", "one/references/a.md" }, files.Keys.ToArray());
            Assert.AreEqual("abcdef1", commit);
        }
        finally
        {
            try { File.Delete(archive); } catch (IOException) { }
        }
    }

    private static async Task<SkillsResult> InstallAsync(
        string destination,
        string command = "install",
        string? removeSkill = null,
        bool noClean = false)
    {
        var handler = new StubHandler(removeSkill);
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5) };
        var client = new GitHubSkillsClient(http, token: null, timeoutSeconds: 5);
        var arguments = new List<string> { command, "--dest", destination, "--repo", "owner/repo" };
        if (noClean) arguments.Add("--no-clean");
        var options = SkillsOptions.Parse(arguments.ToArray());
        var installer = new SkillsInstaller(client, options);
        return await installer.RunAsync(CancellationToken.None);
    }

    private static void AddFile(TarWriter writer, string path, string content)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(content));
        writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, path) { DataStream = stream });
    }

    private static string NewDestination()
        => Path.Combine(TestPaths.Temp, $"veloxdev-skills-test-{Guid.NewGuid():N}");

    private static void Delete(string destination)
    {
        try
        {
            if (Directory.Exists(destination)) Directory.Delete(destination, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private sealed class StubHandler(string? removeSkill) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.ToString();
            if (url == RepoMetadata)
            {
                return Json("""{"default_branch":"main","private":false}""");
            }

            if (url == TreeUrl)
            {
                var entries = new List<string>
                {
                    Entries("one/SKILL.md"),
                    Entries("one/references/a.md"),
                    Entries("one/nested/SKILL.md"),
                };
                if (removeSkill != "two")
                    entries.Add(Entries("two/SKILL.md"));
                entries.Add(Entries("notes.txt"));
                return Json($$"""{"sha":"treesha","tree":[{{string.Join(",", entries)}}]}""");
            }

            if (url.StartsWith(RawRoot, StringComparison.Ordinal))
            {
                var relative = Uri.UnescapeDataString(url[RawRoot.Length..]);
                var content = relative switch
                {
                    "skills/one/SKILL.md" => "# one",
                    "skills/one/references/a.md" => "a",
                    "skills/one/nested/SKILL.md" => "# nested",
                    "skills/two/SKILL.md" => "# two",
                    _ => null,
                };
                if (content is null) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(content, Encoding.UTF8, "text/plain"),
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }

        private static string Entries(string relative)
            => $$"""{"path":"skills/{{relative}}","type":"blob","mode":"100644"}""";

        private static Task<HttpResponseMessage> Json(string body)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            });
    }
}
