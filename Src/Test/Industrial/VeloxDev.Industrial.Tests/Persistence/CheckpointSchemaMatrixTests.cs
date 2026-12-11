using System.Text.RegularExpressions;
using VeloxDev.Core.Test.WorkflowSystem.CompilerEx;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.Industrial.Tests.Support;
using VeloxDev.Serialization;

namespace VeloxDev.Industrial.Tests.Persistence;

/// <summary>
/// Checkpoint schema migration matrix: legacy, current and future documents through both entry points, plus
/// re-keying a pre-version checkpoint whose <see cref="ExecutionCheckpoint.Types"/> is empty.
/// </summary>
[TestClass]
public sealed class CheckpointSchemaMatrixTests
{
    private readonly List<string> _directories = [];

    /// <summary>Gets the per-test output sink.</summary>
    public TestContext TestContext { get; set; } = null!;

    /// <summary>Removes scratch directories.</summary>
    [TestCleanup]
    public void Cleanup()
    {
        foreach (var directory in _directories) Scratch.Delete(directory);
        _directories.Clear();
    }

    /// <summary>A document written before versioning loads through both entries and is normalized to the current version.</summary>
    [TestMethod]
    public async Task LegacyDocument_IsAcceptedByTextAndFile_AndNormalized()
    {
        var legacy = WithoutVersion(Checkpoint().SerializeCheckpoint());

        var fromText = legacy.DeserializeCheckpoint();
        Assert.IsNotNull(fromText);
        Assert.AreEqual(ExecutionCheckpoint.CurrentFormatVersion, fromText.FormatVersion);
        Assert.AreEqual(3, fromText.Attempt);
        Assert.AreEqual("root", fromText.Data);
        Assert.HasCount(4, fromText.Outputs);

        var path = Path.Combine(NewDirectory(), "legacy.json");
        await File.WriteAllTextAsync(path, legacy);
        var fromFile = await new FileCheckpointStore(path).LoadAsync(CancellationToken.None);

        Assert.IsNotNull(fromFile);
        Assert.AreEqual(ExecutionCheckpoint.CurrentFormatVersion, fromFile.FormatVersion);
        Assert.HasCount(4, fromFile.Outputs);
        Assert.AreEqual("A", fromFile.Outputs["n1"]);
        Assert.AreEqual(42L, Convert.ToInt64(fromFile.Outputs["n2"], System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>The current document round-trips through both entries with its payload shape intact.</summary>
    [TestMethod]
    public async Task CurrentDocument_RoundTripsThroughTextAndFile()
    {
        var checkpoint = Checkpoint();
        var text = checkpoint.SerializeCheckpoint();
        StringAssert.Contains(text, $"\"FormatVersion\": {ExecutionCheckpoint.CurrentFormatVersion}");

        var fromText = text.DeserializeCheckpoint();
        AssertCurrent(fromText);

        var path = Path.Combine(NewDirectory(), "current.json");
        await new FileCheckpointStore(path).SaveAsync(checkpoint, CancellationToken.None);
        var fromFile = await new FileCheckpointStore(path).LoadAsync(CancellationToken.None);

        AssertCurrent(fromFile);
    }

    /// <summary>A future or negative version is refused by the text entry and the file store.</summary>
    /// <remarks>
    /// <see cref="ExecutionCheckpoint.CurrentFormatVersion"/> is 3, and 2 is a supported legacy format; the "future"
    /// row therefore starts at 4.
    /// </remarks>
    [TestMethod]
    [DataRow(4)]
    [DataRow(-1)]
    public async Task FutureOrNegativeVersion_IsRejectedByBothEntries(int version)
    {
        var invalid = WithVersion(Checkpoint().SerializeCheckpoint(), version);

        var textError = Assert.ThrowsExactly<InvalidDataException>(() => invalid.DeserializeCheckpoint());
        StringAssert.Contains(textError.Message, "format");

        var path = Path.Combine(NewDirectory(), $"version-{version}.json");
        await File.WriteAllTextAsync(path, invalid);
        var fileError = await Assert.ThrowsExactlyAsync<InvalidDataException>(
            () => new FileCheckpointStore(path).LoadAsync(CancellationToken.None));
        StringAssert.Contains(fileError.Message, path);
    }

    /// <summary>Truncated JSON and unrelated text are corruption, not "nothing was saved".</summary>
    [TestMethod]
    public async Task TruncatedAndUnrelatedFiles_AreReportedAsCorrupt()
    {
        var directory = NewDirectory();
        var truncated = Path.Combine(directory, "truncated.json");
        var complete = Checkpoint().SerializeCheckpoint();
        await File.WriteAllTextAsync(truncated, complete[..(complete.Length / 2)]);

        await Assert.ThrowsExactlyAsync<InvalidDataException>(
            () => new FileCheckpointStore(truncated).LoadAsync(CancellationToken.None));

        var unrelated = Path.Combine(directory, "unrelated.json");
        await File.WriteAllTextAsync(unrelated, "not a checkpoint");
        await Assert.ThrowsExactlyAsync<InvalidDataException>(
            () => new FileCheckpointStore(unrelated).LoadAsync(CancellationToken.None));
    }

    /// <summary>A missing or empty file is "nothing was saved", not corruption.</summary>
    [TestMethod]
    public async Task MissingAndEmptyFiles_MeanNothingWasSaved()
    {
        var directory = NewDirectory();
        var missing = Path.Combine(directory, "missing.json");

        Assert.IsNull(await new FileCheckpointStore(missing).LoadAsync(CancellationToken.None));

        var empty = Path.Combine(directory, "empty.json");
        await File.WriteAllTextAsync(empty, string.Empty);
        Assert.IsNull(await new FileCheckpointStore(empty).LoadAsync(CancellationToken.None));
    }

    /// <summary>Loading a legacy document normalizes it, so saving it back writes the current version.</summary>
    [TestMethod]
    public async Task LegacyDocument_IsRewrittenWithTheCurrentVersion()
    {
        var restored = WithoutVersion(Checkpoint().SerializeCheckpoint()).DeserializeCheckpoint();
        Assert.IsNotNull(restored);
        Assert.AreEqual(ExecutionCheckpoint.CurrentFormatVersion, restored.FormatVersion);

        var path = Path.Combine(NewDirectory(), "rewritten.json");
        await new FileCheckpointStore(path).SaveAsync(restored, CancellationToken.None);

        StringAssert.Contains(
            await File.ReadAllTextAsync(path),
            $"\"FormatVersion\": {ExecutionCheckpoint.CurrentFormatVersion}");
    }

    /// <summary>A legacy checkpoint with no Types maps positionally onto a same-sized graph.</summary>
    [TestMethod]
    public void Rekey_LegacyCheckpointWithoutTypes_MapsPositionally()
    {
        var (start, _) = BuildChain(3);
        var graph = ProbeGraph.Compile(start);
        var legacy = new ExecutionCheckpoint
        {
            Attempt = 2,
            Data = "seed",
            Outputs = new Dictionary<string, object?> { ["a"] = "A", ["b"] = "B", ["c"] = "C" },
            Shape = ["a", "b", "c"],
            Types = [],
        };

        var rekeyed = ExecutionCheckpoint.Rekey(legacy, graph);

        Assert.AreEqual(2, rekeyed.Attempt);
        Assert.AreEqual("seed", rekeyed.Data);
        Assert.HasCount(3, rekeyed.Shape);
        Assert.HasCount(3, rekeyed.Types);
        Assert.HasCount(3, rekeyed.Outputs);
        Assert.AreEqual("A", rekeyed.Outputs[rekeyed.Shape[0]]);
        Assert.AreEqual("B", rekeyed.Outputs[rekeyed.Shape[1]]);
        Assert.AreEqual("C", rekeyed.Outputs[rekeyed.Shape[2]]);
    }

    /// <summary>A legacy checkpoint whose node count differs from the graph is refused.</summary>
    [TestMethod]
    public void Rekey_SizeMismatch_IsRefused()
    {
        var (start, _) = BuildChain(2);
        var graph = ProbeGraph.Compile(start);
        var legacy = new ExecutionCheckpoint
        {
            Shape = ["a", "b", "c"],
            Types = [],
        };

        Assert.ThrowsExactly<InvalidOperationException>(() => ExecutionCheckpoint.Rekey(legacy, graph));
    }

    private static void AssertCurrent(ExecutionCheckpoint? checkpoint)
    {
        Assert.IsNotNull(checkpoint);
        Assert.AreEqual(ExecutionCheckpoint.CurrentFormatVersion, checkpoint.FormatVersion);
        Assert.AreEqual(3, checkpoint.Attempt);
        Assert.AreEqual(1, checkpoint.ActiveRedirectTarget);
        Assert.AreEqual("root", checkpoint.Data);
        CollectionAssert.AreEqual(new[] { "n1", "n2", "n3", "n4" }, checkpoint.Shape);
        CollectionAssert.AreEqual(
            new[] { "ProbeNode", "ProbeNode", "ProbeNode", "ProbeNode" }, checkpoint.Types);
        Assert.HasCount(4, checkpoint.Outputs);
        Assert.AreEqual("A", checkpoint.Outputs["n1"]);
        Assert.AreEqual(42L, Convert.ToInt64(checkpoint.Outputs["n2"], System.Globalization.CultureInfo.InvariantCulture));
        var nested = Assert.IsInstanceOfType<Dictionary<string, object?>>(checkpoint.Outputs["n3"]);
        Assert.AreEqual("B", nested["nested"]);
        Assert.IsNull(checkpoint.Outputs["n4"]);
    }

    private static (ProbeNode Start, List<ProbeNode> Nodes) BuildChain(int count)
    {
        var nodes = new List<ProbeNode>(count);
        for (var index = 0; index < count; index++)
            nodes.Add(new ProbeNode($"n{index}") { Handler = (_, _) => "ok" });

        for (var index = 0; index + 1 < count; index++)
            ProbeGraph.Wire(nodes[index], nodes[index + 1]);

        return (nodes[0], nodes);
    }

    private string NewDirectory()
    {
        var directory = Scratch.Create();
        _directories.Add(directory);
        return directory;
    }

    private static ExecutionCheckpoint Checkpoint() => new()
    {
        Attempt = 3,
        ActiveRedirectTarget = 1,
        Data = "root",
        Outputs = new Dictionary<string, object?>
        {
            ["n1"] = "A",
            ["n2"] = 42L,
            ["n3"] = new Dictionary<string, object?> { ["nested"] = "B" },
            ["n4"] = null,
        },
        Shape = ["n1", "n2", "n3", "n4"],
        Types = ["ProbeNode", "ProbeNode", "ProbeNode", "ProbeNode"],
    };

    private static string WithVersion(string json, int version)
        => Regex.Replace(json, "\"FormatVersion\"\\s*:\\s*-?\\d+", $"\"FormatVersion\": {version}");

    private static string WithoutVersion(string json)
        => Regex.Replace(json, "\\s*\"FormatVersion\"\\s*:\\s*-?\\d+\\s*,?", string.Empty);
}
