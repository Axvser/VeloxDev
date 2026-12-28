using System.Text.RegularExpressions;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.Industrial.Tests.Support;
using VeloxDev.Serialization;

namespace VeloxDev.Industrial.Tests.Persistence;

/// <summary>
/// Checkpoint format versioning: a newer document is refused, a legacy one is accepted and normalized, and every
/// new save carries the current version.
/// </summary>
[TestClass]
public sealed class CheckpointVersionTests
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

    /// <summary>A freshly written checkpoint declares the format this build writes.</summary>
    [TestMethod]
    public void ASavedCheckpoint_CarriesTheCurrentFormatVersion()
    {
        var json = Checkpoint().SerializeCheckpoint();

        StringAssert.Contains(
            json,
            $"\"FormatVersion\": {ExecutionCheckpoint.CurrentFormatVersion}",
            "a checkpoint without a version cannot be rejected safely by a future build");
    }

    /// <summary>A document from a newer build is refused by the text entry point.</summary>
    [TestMethod]
    public void AFutureFormatVersion_IsRejectedByText()
    {
        var future = WithVersion(Checkpoint().SerializeCheckpoint(), ExecutionCheckpoint.CurrentFormatVersion + 1);

        var exception = Assert.ThrowsExactly<InvalidDataException>(() => future.DeserializeCheckpoint());

        StringAssert.Contains(exception.Message, "format", "the failure must name the version mismatch");
    }

    /// <summary>A document from a newer build is refused by the file store too.</summary>
    [TestMethod]
    public async Task AFutureFormatVersion_IsRejectedByFileStore()
    {
        var path = Path.Combine(NewDirectory(), "run.json");
        await File.WriteAllTextAsync(
            path,
            WithVersion(Checkpoint().SerializeCheckpoint(), ExecutionCheckpoint.CurrentFormatVersion + 1));

        var exception = await Assert.ThrowsExactlyAsync<InvalidDataException>(
            () => new FileCheckpointStore(path).LoadAsync(CancellationToken.None));

        StringAssert.Contains(exception.Message, path);
    }

    /// <summary>A document written before versioning is accepted and normalized to the current version.</summary>
    [TestMethod]
    public void ALegacyDocumentWithoutAVersion_IsAcceptedAndNormalized()
    {
        var legacy = WithoutVersion(Checkpoint().SerializeCheckpoint());

        var restored = legacy.DeserializeCheckpoint();

        Assert.IsNotNull(restored, "a missing FormatVersion is the legacy format, not corruption");
        Assert.AreEqual(ExecutionCheckpoint.CurrentFormatVersion, restored.FormatVersion);
    }

    /// <summary>A negative version is corruption, not a legacy document.</summary>
    [TestMethod]
    public void ANegativeFormatVersion_IsRejected()
    {
        var invalid = WithVersion(Checkpoint().SerializeCheckpoint(), -1);

        Assert.ThrowsExactly<InvalidDataException>(() => invalid.DeserializeCheckpoint());
    }

    private string NewDirectory()
    {
        var directory = Scratch.Create();
        _directories.Add(directory);
        return directory;
    }

    private static ExecutionCheckpoint Checkpoint() => new()
    {
        Attempt = 1,
        Data = "root",
        Outputs = new Dictionary<string, object?> { ["n1"] = "A" },
        Shape = ["n1"],
        Types = ["ProbeNode"],
    };

    private static string WithVersion(string json, int version)
        => Regex.Replace(json, "\"FormatVersion\"\\s*:\\s*-?\\d+", $"\"FormatVersion\": {version}");

    private static string WithoutVersion(string json)
        => Regex.Replace(json, "\\s*\"FormatVersion\"\\s*:\\s*-?\\d+\\s*,?", string.Empty);
}
