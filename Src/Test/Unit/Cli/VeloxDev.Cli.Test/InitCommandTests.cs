using System.Text.Json;
using VeloxDev.Serialization;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Cli.Test;

[TestClass]
public sealed class InitCommandTests
{
    [TestMethod]
    public void CreatesAnEmptyArchiveAndManifest()
    {
        var directory = Path.Combine(Path.GetTempPath(), "veloxdev-cli-init-" + Guid.NewGuid().ToString("N"));
        try
        {
            var archive = Path.Combine(directory, "graph.json");
            var manifest = Path.Combine(directory, "graph.manifest.json");
            var options = CliOptions.Parse(["init", "--archive", archive, "--manifest", manifest]);

            Assert.AreEqual(0, InitCommand.Run(options));
            Assert.IsTrue(File.Exists(archive));
            Assert.IsTrue(File.Exists(manifest));

            var tree = VeloxJsonSerializer.Deserialize(File.ReadAllText(archive), typeof(TreeDefaultViewModel));
            Assert.IsInstanceOfType<TreeDefaultViewModel>(tree);

            using var json = JsonDocument.Parse(File.ReadAllText(manifest));
            Assert.AreEqual(JsonValueKind.Array, json.RootElement.GetProperty("assemblies").ValueKind);
            Assert.IsFalse(json.RootElement.GetProperty("allowExecution").GetBoolean());
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [TestMethod]
    public void RefusesToOverwriteWithoutForce()
    {
        var directory = Path.Combine(Path.GetTempPath(), "veloxdev-cli-init-" + Guid.NewGuid().ToString("N"));
        try
        {
            var archive = Path.Combine(directory, "graph.json");
            InitCommand.Run(CliOptions.Parse(["init", "--archive", archive]));

            Assert.ThrowsExactly<CliUsageException>(
                () => InitCommand.Run(CliOptions.Parse(["init", "--archive", archive])));
            Assert.AreEqual(0, InitCommand.Run(CliOptions.Parse(["init", "--archive", archive, "--force"])));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [TestMethod]
    public void WritesTheRequestedRootType()
    {
        var directory = Path.Combine(Path.GetTempPath(), "veloxdev-cli-init-" + Guid.NewGuid().ToString("N"));
        try
        {
            var archive = Path.Combine(directory, "graph.json");
            InitCommand.Run(CliOptions.Parse([
                "init", "--archive", archive, "--root-type", "Demo.ViewModels.TreeViewModel",
            ]));

            using var json = JsonDocument.Parse(File.ReadAllText(archive + WorkflowArchive.ManifestSuffix));
            Assert.AreEqual("Demo.ViewModels.TreeViewModel", json.RootElement.GetProperty("rootType").GetString());
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }
}
