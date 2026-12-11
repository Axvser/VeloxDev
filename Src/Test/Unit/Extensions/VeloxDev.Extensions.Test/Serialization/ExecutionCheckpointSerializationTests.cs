using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.Serialization;
using VeloxDev.WorkflowSystem;
using VeloxDev.Testing;

namespace VeloxDev.Extensions.Test.Serialization;

/// <summary>
/// Persisting a run's place: the JSON form of <see cref="ExecutionCheckpoint"/> and the file-backed store.
/// <para>
/// The point of the round trip is the payloads — a checkpoint carries whatever the graph's nodes produced, and
/// <see cref="object"/>-typed values are the ones the format reshapes rather than copies: JSON has a single
/// integer type, so an integer payload comes back as a <see cref="long"/>, and a node that produced null has to
/// come back as null rather than absent. So these use payloads of several kinds rather than the strings a JSON
/// writer handles for free.
/// </para>
/// </summary>
[TestClass]
public class ExecutionCheckpointSerializationTests
{
    private static ExecutionCheckpoint Checkpoint() => new()
    {
        Attempt = 2,
        ActiveRedirectTarget = 1,
        Data = new Dictionary<string, object?> { ["n1"] = "A", ["n2"] = 42 },
        Outputs = new Dictionary<string, object?>
        {
            ["n1"] = "A",
            ["n2"] = 42,
            ["n3"] = new Dictionary<string, object?> { ["nested"] = "B" },
            ["n4"] = null,
        },
        Shape = ["n1", "n2", "n3", "n4"],
    };

    [TestMethod]
    public void ACheckpointWithNoRedirectOrData_RoundTrips()
    {
        // Every node completed without a redirect and produced no payload — the ordinary case for a
        // checkpointed chain. The nullable members are written as null and must be consumed on the way back,
        // or the next member sees the null literal where it expects a comma.
        var checkpoint = new ExecutionCheckpoint
        {
            Attempt = 1,
            ActiveRedirectTarget = null,
            Data = null,
            Outputs = new Dictionary<string, object?> { ["n1"] = null },
            Shape = ["n1"],
            Types = ["SlowNodeViewModel"],
        };

        var restored = checkpoint.SerializeCheckpoint().DeserializeCheckpoint();

        Assert.IsNotNull(restored, "a checkpoint with null optional members must still deserialize");
        Assert.IsNull(restored.ActiveRedirectTarget);
        Assert.IsNull(restored.Data);
        Assert.IsNull(restored.Outputs["n1"]);
    }

    [TestMethod]
    public void ACheckpoint_RoundTripsThroughJson()
    {
        var restored = Checkpoint().SerializeCheckpoint().DeserializeCheckpoint();

        Assert.IsNotNull(restored);
        Assert.AreEqual(2, restored.Attempt);
        Assert.AreEqual(1, restored.ActiveRedirectTarget);
        CollectionAssert.AreEqual(new[] { "n1", "n2", "n3", "n4" }, restored.Shape);

        var payload = Assert.IsInstanceOfType<Dictionary<string, object?>>(restored.Data,
            "a dictionary payload has to come back as a dictionary");
        Assert.AreEqual("A", payload["n1"]);
        var n2 = Assert.IsInstanceOfType<long>(payload["n2"], "JSON has one integer type — see the note on CheckpointEx");
        Assert.AreEqual(42L, n2);

        Assert.AreEqual("A", restored.Outputs["n1"]);
        Assert.AreEqual(42L, restored.Outputs["n2"]);
        var nested = Assert.IsInstanceOfType<Dictionary<string, object?>>(restored.Outputs["n3"]);
        Assert.AreEqual("B", nested["nested"]);
        Assert.IsNull(restored.Outputs["n4"], "a node that produced null is recorded as having produced null");
    }

    /// <summary>
    /// The v2 members are part of the same document, not a side file: mode, edge fingerprint, activation and edge
    /// buffers, loop iterations and token counters all survive a JSON round trip.
    /// </summary>
    [TestMethod]
    public void AV2Checkpoint_RoundTripsModeAndPlanState()
    {
        var checkpoint = new ExecutionCheckpoint
        {
            FormatVersion = ExecutionCheckpoint.CurrentFormatVersion,
            Mode = (int)GraphMode.Cyclic,
            Shape = ["a", "b"],
            Types = ["NodeDefaultViewModel", "NodeDefaultViewModel"],
            Outputs = new Dictionary<string, object?> { ["a"] = "A" },
            EdgeShape = ["a->b#0", "b->a#0"],
            ActivationStates = new Dictionary<string, int>
            {
                ["a"] = (int)NodeActivationState.Completed,
                ["b"] = (int)NodeActivationState.Inactive,
            },
            EdgeBuffers =
            [
                new EdgeArrivalCheckpoint
                {
                    EdgeKey = "b->a#0",
                    Value = "B",
                    TokenId = 7,
                    RootTokenId = 3,
                    Iteration = 2,
                    PassEpoch = 1,
                },
            ],
            LoopIterations = new Dictionary<string, int> { ["a"] = 2 },
            NextTokenId = 9,
            TokensInFlight = 1,
        };

        var restored = checkpoint.SerializeCheckpoint().DeserializeCheckpoint();

        Assert.IsNotNull(restored);
        Assert.AreEqual(ExecutionCheckpoint.CurrentFormatVersion, restored.FormatVersion);
        Assert.AreEqual((int)GraphMode.Cyclic, restored.Mode);
        CollectionAssert.AreEqual(checkpoint.EdgeShape, restored.EdgeShape);
        Assert.AreEqual((int)NodeActivationState.Completed, restored.ActivationStates["a"]);
        Assert.AreEqual((int)NodeActivationState.Inactive, restored.ActivationStates["b"]);
        Assert.HasCount(1, restored.EdgeBuffers);
        var arrival = restored.EdgeBuffers[0];
        Assert.AreEqual("b->a#0", arrival.EdgeKey);
        Assert.AreEqual("B", arrival.Value);
        Assert.AreEqual(7L, arrival.TokenId);
        Assert.AreEqual(3L, arrival.RootTokenId);
        Assert.AreEqual(2, arrival.Iteration);
        Assert.AreEqual(1, arrival.PassEpoch);
        Assert.AreEqual(2, restored.LoopIterations["a"]);
        Assert.AreEqual(9L, restored.NextTokenId);
        Assert.AreEqual(1, restored.TokensInFlight);
    }

    /// <summary>A document written before Mode existed carries none of the v2 members; it loads as the PNFJ path.</summary>
    [TestMethod]
    public void ALegacyCheckpointWithoutMode_LoadsAsPnfj()
    {
        var json = new ExecutionCheckpoint
        {
            Shape = ["n1"],
            Types = ["NodeDefaultViewModel"],
            Outputs = new Dictionary<string, object?> { ["n1"] = "A" },
        }.SerializeCheckpoint();

        json = Regex.Replace(json, "\\s*\"FormatVersion\"\\s*:\\s*-?\\d+\\s*,?", "");
        json = Regex.Replace(json, "\\s*\"Mode\"\\s*:\\s*-?\\d+\\s*,?", "");

        var restored = json.DeserializeCheckpoint();

        Assert.IsNotNull(restored);
        Assert.AreEqual((int)GraphMode.Pnfj, restored!.Mode);
        Assert.IsEmpty(restored.EdgeShape);
        Assert.IsEmpty(restored.ActivationStates);
        Assert.IsEmpty(restored.LoopIterations);
    }

    [TestMethod]
    public void AnEmptyOrUnrelatedText_LoadsNothing()
    {
        Assert.IsNull("".DeserializeCheckpoint());
        Assert.IsNull("not a checkpoint".DeserializeCheckpoint());
    }

    /// <summary>A new store over the same file is the case a file store exists for: the process that took the place is gone.</summary>
    [TestMethod]
    public async Task FileCheckpointStore_KeepsThePlace_AcrossInstances()
    {
        var path = Path.Combine(TestPaths.Temp, $"veloxdev-checkpoint-{Guid.NewGuid():N}.json");
        try
        {
            await new FileCheckpointStore(path).SaveAsync(Checkpoint(), CancellationToken.None);

            var loaded = await new FileCheckpointStore(path).LoadAsync(CancellationToken.None);

            Assert.IsNotNull(loaded);
            Assert.AreEqual(2, loaded.Attempt);
            Assert.AreEqual("A", loaded.Outputs["n1"]);
            Assert.AreEqual(42L, loaded.Outputs["n2"]);
            Assert.IsInstanceOfType<Dictionary<string, object?>>(loaded.Outputs["n3"]);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    /// <summary>A save replaces the last one: a store holds a place, not a history.</summary>
    [TestMethod]
    public async Task FileCheckpointStore_SaveReplacesWhatWasThere()
    {
        var path = Path.Combine(TestPaths.Temp, $"veloxdev-checkpoint-{Guid.NewGuid():N}.json");
        try
        {
            var store = new FileCheckpointStore(path);
            await store.SaveAsync(Checkpoint(), CancellationToken.None);

            var later = Checkpoint();
            later.Attempt = 3;
            later.Outputs = new Dictionary<string, object?> { ["n1"] = "later" };
            await store.SaveAsync(later, CancellationToken.None);

            var loaded = await store.LoadAsync(CancellationToken.None);
            Assert.IsNotNull(loaded);
            Assert.AreEqual(3, loaded.Attempt);
            Assert.HasCount(1, loaded.Outputs);
            Assert.AreEqual("later", loaded.Outputs["n1"]);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [TestMethod]
    public async Task FileCheckpointStore_WithNoFileYet_LoadsNothing()
    {
        var path = Path.Combine(TestPaths.Temp, $"veloxdev-checkpoint-{Guid.NewGuid():N}.json");

        var loaded = await new FileCheckpointStore(path).LoadAsync(CancellationToken.None);

        Assert.IsNull(loaded, "nothing has been saved yet");
        Assert.IsFalse(File.Exists(path), "and reading must not create the file");
    }
}
