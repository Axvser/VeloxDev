using System.Text.Json;
using VeloxDev.Testing;

namespace VeloxDev.Cli.Test;

[TestClass]
public sealed class NuGetDependencyRestorerTests
{
    [TestMethod]
    public void BuildProjectPinsEveryPackageAndSource()
    {
        var xml = NuGetDependencyRestorer.BuildProjectXml(
            [new ArchivePackage("MyCompany.Nodes", "1.2.3")],
            @"C:\cache\packages",
            ["https://feed.example/v3/index.json"]);

        StringAssert.Contains(xml, "MyCompany.Nodes");
        StringAssert.Contains(xml, "1.2.3");
        StringAssert.Contains(xml, "https://feed.example/v3/index.json");
        StringAssert.Contains(xml, "net10.0");
    }

    [TestMethod]
    public void ParseCopiesLibAssembliesForTheTarget()
    {
        using var temp = new TemporaryDirectory();
        var packageRoot = Path.Combine(temp.Path, "packages");
        var output = Path.Combine(temp.Path, "out");
        var packageDir = Path.Combine(packageRoot, "my.plugin", "1.0.0", "lib", "net10.0");
        Directory.CreateDirectory(packageDir);
        File.WriteAllBytes(Path.Combine(packageDir, "My.Plugin.dll"), [1, 2, 3]);

        var assets = Path.Combine(temp.Path, "project.assets.json");
        File.WriteAllText(assets, JsonSerializer.Serialize(new
        {
            packageFolders = new Dictionary<string, object> { [packageRoot] = new { } },
            targets = new Dictionary<string, object>
            {
                ["net10.0"] = new Dictionary<string, object>
                {
                    ["My.Plugin/1.0.0"] = new
                    {
                        compile = new Dictionary<string, object> { ["lib/net10.0/My.Plugin.dll"] = new { } },
                    },
                },
            },
            libraries = new Dictionary<string, object>
            {
                ["My.Plugin/1.0.0"] = new { path = "my.plugin/1.0.0" },
            },
        }));

        var paths = NuGetDependencyRestorer.ParseAndCopy(
            assets, packageRoot, output, [new ArchivePackage("My.Plugin", "1.0.0")]);

        Assert.AreEqual(1, paths.Count);
        Assert.IsTrue(File.Exists(Path.Combine(output, "My.Plugin.dll")));
    }

    [TestMethod]
    public void RequiredSignatureFailsBeforeCopyingAnUnsignedPackage()
    {
        using var temp = new TemporaryDirectory();
        var packageRoot = Path.Combine(temp.Path, "packages");
        var output = Path.Combine(temp.Path, "out");
        var packageDir = Path.Combine(packageRoot, "my.plugin", "1.0.0", "lib", "net10.0");
        Directory.CreateDirectory(packageDir);
        File.WriteAllBytes(Path.Combine(packageDir, "My.Plugin.dll"), [1, 2, 3]);

        var assets = Path.Combine(temp.Path, "project.assets.json");
        File.WriteAllText(assets, JsonSerializer.Serialize(new
        {
            packageFolders = new Dictionary<string, object> { [packageRoot] = new { } },
            targets = new Dictionary<string, object>
            {
                ["net10.0"] = new Dictionary<string, object>
                {
                    ["My.Plugin/1.0.0"] = new
                    {
                        compile = new Dictionary<string, object> { ["lib/net10.0/My.Plugin.dll"] = new { } },
                    },
                },
            },
            libraries = new Dictionary<string, object>
            {
                ["My.Plugin/1.0.0"] = new { path = "my.plugin/1.0.0" },
            },
        }));

        Assert.ThrowsExactly<InvalidDataException>(() => NuGetDependencyRestorer.ParseAndCopy(
            assets, packageRoot, output,
            [new ArchivePackage("My.Plugin", "1.0.0", RequireSignature: true)]));

        Assert.IsFalse(File.Exists(Path.Combine(output, "My.Plugin.dll")));
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(TestPaths.Temp, "veloxdev-restore-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try { Directory.Delete(Path, true); } catch { }
        }
    }
}
