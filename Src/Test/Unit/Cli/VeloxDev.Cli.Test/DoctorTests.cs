using System.Text.Json;
using CliWrap;
using CliWrap.Buffered;
using WrappedCli = CliWrap.Cli;

namespace VeloxDev.Cli.Test;

/// <summary>Runs the actual <c>doctor</c> command and reads its exit code and JSON report.</summary>
[TestClass]
public class DoctorTests
{
    [TestMethod]
    public async Task AValidArchiveReportsOk()
    {
        using var fixture = new TestArchive();
        var archive = fixture.WriteTree(TestArchive.TreeWithOneNode(out _));

        var result = await RunDoctorAsync("--archive", archive, "--json");
        Assert.AreEqual(0, result.ExitCode, result.StandardError);

        using var document = JsonDocument.Parse(result.StandardOutput);
        Assert.AreEqual(0, document.RootElement.GetProperty("errors").GetInt32());
        var archiveCheck = Check(document, "archive");
        Assert.AreEqual("ok", archiveCheck.GetProperty("status").GetString());
        Assert.AreEqual("ok", Check(document, "runtime").GetProperty("status").GetString());
        StringAssert.StartsWith(Check(document, "execution").GetProperty("message").GetString()!, "disabled");
    }

    [TestMethod]
    public async Task AMissingOrUnparseableInputExitsOne()
    {
        using var fixture = new TestArchive();
        var archive = fixture.WriteTree(TestArchive.TreeWithOneNode(out _));

        var missing = await RunDoctorAsync("--archive", Path.Combine(fixture.Directory, "absent.json"), "--json");
        Assert.AreEqual(1, missing.ExitCode);
        using (var document = JsonDocument.Parse(missing.StandardOutput))
            Assert.AreEqual("error", document.RootElement.GetProperty("status").GetString());

        var badManifest = Path.Combine(fixture.Directory, "bad.manifest.json");
        File.WriteAllText(badManifest, "{ not json");
        var bad = await RunDoctorAsync("--archive", archive, "--manifest", badManifest, "--json");
        Assert.AreEqual(1, bad.ExitCode);
        using (var document = JsonDocument.Parse(bad.StandardOutput))
        {
            Assert.IsTrue(document.RootElement.GetProperty("errors").GetInt32() > 0);
            Assert.AreEqual("error", Check(document, "archive").GetProperty("status").GetString());
        }

        var missingAssembly = await RunDoctorAsync("--archive", archive, "--assembly", "absent.dll", "--json");
        Assert.AreEqual(1, missingAssembly.ExitCode);
    }

    [TestMethod]
    public async Task HttpTokenPresenceIsChecked()
    {
        using var fixture = new TestArchive();
        var archive = fixture.WriteTree(TestArchive.TreeWithOneNode(out _));

        var present = await RunDoctorAsync(
            "--archive", archive, "--http", "--http-token", "secret", "--json");
        Assert.AreEqual(0, present.ExitCode, present.StandardError);
        using (var document = JsonDocument.Parse(present.StandardOutput))
            Assert.AreEqual("ok", Check(document, "http-token").GetProperty("status").GetString());

        // doctor deliberately reports a missing token as a check, not as a usage error.
        var absent = await RunDoctorAsync("--http", "--json");
        Assert.AreEqual(1, absent.ExitCode);
        using (var document = JsonDocument.Parse(absent.StandardOutput))
            Assert.AreEqual("error", Check(document, "http-token").GetProperty("status").GetString());
    }

    [TestMethod]
    public async Task PluginTrustIsCheckedWithoutLoadingCode()
    {
        using var fixture = new TestArchive();
        var archive = fixture.WriteTree(TestArchive.TreeWithOneNode(out _));

        var allowlist = Path.Combine(fixture.Directory, "allow.txt");
        File.WriteAllText(allowlist, "# one trusted hash\n" + new string('A', 64) + "  lib/One.dll\n");
        var ok = await RunDoctorAsync("--archive", archive, "--plugin-allowlist", allowlist, "--json");
        Assert.AreEqual(0, ok.ExitCode, ok.StandardError);
        using (var document = JsonDocument.Parse(ok.StandardOutput))
        {
            var check = Check(document, "plugin-trust");
            Assert.AreEqual("ok", check.GetProperty("status").GetString());
            StringAssert.Contains(check.GetProperty("message").GetString()!, "1 hash");
        }

        var missing = await RunDoctorAsync(
            "--archive", archive, "--plugin-allowlist", Path.Combine(fixture.Directory, "absent.txt"), "--json");
        Assert.AreEqual(1, missing.ExitCode, missing.StandardError);
        using (var document = JsonDocument.Parse(missing.StandardOutput))
            Assert.AreEqual("error", Check(document, "plugin-trust").GetProperty("status").GetString());

        var malformed = Path.Combine(fixture.Directory, "malformed.txt");
        File.WriteAllText(malformed, "this is not a hash\n");
        var bad = await RunDoctorAsync("--archive", archive, "--plugin-allowlist", malformed, "--json");
        Assert.AreEqual(1, bad.ExitCode, bad.StandardError);
        using (var document = JsonDocument.Parse(bad.StandardOutput))
            Assert.AreEqual("error", Check(document, "plugin-trust").GetProperty("status").GetString());
    }

    private static JsonElement Check(JsonDocument document, string name)
        => document.RootElement.GetProperty("checks").EnumerateArray()
            .First(check => check.GetProperty("name").GetString() == name);

    private static async Task<BufferedCommandResult> RunDoctorAsync(params string[] args)
    {
        var (cli, cliDirectory) = CliLocation();
        return await WrappedCli.Wrap("dotnet")
            .WithArguments([cli, "doctor", .. args])
            .WithWorkingDirectory(cliDirectory)
            .WithValidation(CommandResultValidation.None)
            .ExecuteBufferedAsync();
    }

    private static (string Cli, string Directory) CliLocation()
    {
        var testDirectory = new DirectoryInfo(AppContext.BaseDirectory);
        var configuration = testDirectory.Parent!.Name;

        var root = testDirectory;
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "VeloxDev.slnx")))
            root = root.Parent;

        Assert.IsNotNull(root, "could not locate VeloxDev.slnx above " + AppContext.BaseDirectory);
        var cliDirectory = Path.Combine(root!.FullName, "Src", "Cli", "VeloxDev.Cli", "bin", configuration, "net8.0");
        var cli = Path.Combine(cliDirectory, "veloxdev.dll");
        Assert.IsTrue(File.Exists(cli), $"The CLI was not built at its own output: {cli}");
        return (cli, cliDirectory);
    }
}
