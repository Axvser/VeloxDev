using VeloxDev.Core.Test.WorkflowSystem.CompilerEx;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.Test.WorkflowSystem.InputModel;

/// <summary>
/// Part 1/4: the unified input contract. A node input is one arrival set; node-keyed and edge-keyed lookups are
/// projections over it, and an ambiguous projection reports failure rather than picking a value.
/// </summary>
[TestClass]
public class NodeInputTests
{
    private static InputArrival Arrival(INodeComponent? source, int edgeId, object? value = null, string? edgeKey = null)
        => new(source, edgeId, edgeKey, value);

    [TestMethod]
    public void Empty_HasNoArrivals()
    {
        var input = NodeInput.Empty;

        Assert.AreEqual(0, input.Count);
        Assert.IsTrue(input.IsEmpty);
        Assert.IsFalse(input.IsSingle);
        Assert.IsFalse(input.IsJoin);
        Assert.AreEqual(0, input.DeclaredCount);
        Assert.HasCount(0, input.Arrivals);
        Assert.IsNotNull(input.Activation);
        Assert.AreEqual(0, input.Activation.Count);
    }

    [TestMethod]
    public void Single_ExposesTheArrivalAndValue()
    {
        var arrival = Arrival(null, -1, "seed", "entry");
        var input = NodeInput.Single(arrival);

        Assert.AreEqual(1, input.Count);
        Assert.IsTrue(input.IsSingle);
        Assert.IsFalse(input.IsEmpty);
        Assert.IsFalse(input.IsJoin);
        Assert.AreEqual(1, input.DeclaredCount);
        Assert.AreEqual("seed", input.Value);
        Assert.HasCount(1, input.Arrivals);
        Assert.AreEqual(arrival, input.Arrivals[0]);
    }

    [TestMethod]
    public void Many_KeepsArrivalOrder()
    {
        var first = Arrival(null, 1, "a");
        var second = Arrival(null, 2, "b");
        var input = NodeInput.Many(new[] { first, second });

        Assert.AreEqual(2, input.Count);
        Assert.IsFalse(input.IsSingle);
        Assert.IsFalse(input.IsEmpty);
        Assert.IsTrue(input.IsJoin);
        Assert.AreEqual(2, input.DeclaredCount);
        Assert.HasCount(2, input.Arrivals);
        Assert.AreEqual(first, input.Arrivals[0]);
        Assert.AreEqual(second, input.Arrivals[1]);
    }

    [TestMethod]
    public void Many_SingleActiveArrival_StaysAJoinWithDeclaredCount()
    {
        var source = new ProbeNode("source");
        var arrival = Arrival(source, 3, "winner");
        var input = NodeInput.Many(new[] { arrival }, declaredCount: 2);

        Assert.IsTrue(input.IsJoin);
        Assert.AreEqual(2, input.DeclaredCount);
        Assert.AreEqual(1, input.Count);
        Assert.IsTrue(input.IsSingle);
        Assert.AreEqual("winner", input.Value);

        Assert.IsTrue(input.TryGetEdge(3, out var edgeValue), "a one-arrival join still answers by edge");
        Assert.AreEqual("winner", edgeValue);

        Assert.IsTrue(input.TryGetNode(source, out var nodeValue), "a one-arrival join still answers by node");
        Assert.AreEqual("winner", nodeValue);
    }

    [TestMethod]
    public void Many_NoActiveArrivals_StaysAJoin()
    {
        var input = NodeInput.Many(Array.Empty<InputArrival>(), declaredCount: 2);

        Assert.IsTrue(input.IsJoin);
        Assert.AreEqual(2, input.DeclaredCount);
        Assert.AreEqual(0, input.Count);
        Assert.IsTrue(input.IsEmpty);
        Assert.HasCount(0, input.Arrivals);
        Assert.ThrowsExactly<InvalidOperationException>(() => { _ = input.Value; });
    }

    [TestMethod]
    public void Many_DefaultDeclaredCount_UsesActiveCountButStaysAJoin()
    {
        var input = NodeInput.Many(new[] { Arrival(null, 1, "a") });

        Assert.IsTrue(input.IsJoin);
        Assert.AreEqual(1, input.DeclaredCount);
        Assert.AreEqual(1, input.Count);
        Assert.AreEqual("a", input.Value);
    }

    [TestMethod]
    public void SingleAndManyWithOneArrival_DifferOnlyByShape()
    {
        var arrival = Arrival(null, 5, "same");
        var single = NodeInput.Single(arrival);
        var join = NodeInput.Many(new[] { arrival });

        Assert.AreEqual(single.Count, join.Count);
        Assert.AreEqual(single.Value, join.Value);
        Assert.AreEqual(single.Arrivals[0], join.Arrivals[0]);
        Assert.AreEqual(1, single.DeclaredCount);
        Assert.AreEqual(single.DeclaredCount, join.DeclaredCount);

        Assert.IsFalse(single.IsJoin);
        Assert.IsTrue(join.IsJoin);
    }

    [TestMethod]
    public void Many_CopiesTheCallersList()
    {
        var arrivals = new List<InputArrival> { Arrival(null, 1, "a"), Arrival(null, 2, "b") };
        var input = NodeInput.Many(arrivals);

        arrivals.Clear();

        Assert.AreEqual(2, input.Count, "the input owns its arrivals");
    }

    [TestMethod]
    public void Value_ThrowsWhenEmpty()
    {
        Assert.ThrowsExactly<InvalidOperationException>(() => { _ = NodeInput.Empty.Value; });
    }

    [TestMethod]
    public void Value_ThrowsWhenMany()
    {
        var input = NodeInput.Many(new[] { Arrival(null, 1, "a"), Arrival(null, 2, "b") });
        Assert.ThrowsExactly<InvalidOperationException>(() => { _ = input.Value; });
    }

    [TestMethod]
    public void TryGetNode_TwoArrivalsFromTheSameSourceAreAmbiguous()
    {
        var source = new ProbeNode("source");
        var input = NodeInput.Many(new[] { Arrival(source, 1, "first"), Arrival(source, 2, "second") });

        Assert.IsFalse(input.TryGetNode(source, out var value));
        Assert.IsNull(value);
    }

    [TestMethod]
    public void TryGetNode_DistinctSourcesReturnTheirOwnValues()
    {
        var left = new ProbeNode("left");
        var right = new ProbeNode("right");
        var input = NodeInput.Many(new[] { Arrival(left, 1, "L"), Arrival(right, 2, "R") });

        Assert.IsTrue(input.TryGetNode(left, out var leftValue));
        Assert.AreEqual("L", leftValue);

        Assert.IsTrue(input.TryGetNode(right, out var rightValue));
        Assert.AreEqual("R", rightValue);

        Assert.IsFalse(input.TryGetNode(new ProbeNode("absent"), out var missing));
        Assert.IsNull(missing);
    }

    [TestMethod]
    public void TryGetNode_DoesNotMatchAnEntrySeed()
    {
        var input = NodeInput.Single(Arrival(null, -1, "seed"));

        Assert.IsFalse(input.TryGetNode(null!, out var value));
        Assert.IsNull(value);
    }

    [TestMethod]
    public void TryGetEdge_ReturnsTheEdgeValue()
    {
        var input = NodeInput.Many(new[] { Arrival(null, 7, "seven"), Arrival(null, 8, "eight") });

        Assert.IsTrue(input.TryGetEdge(8, out var value));
        Assert.AreEqual("eight", value);

        Assert.IsFalse(input.TryGetEdge(9, out var missing));
        Assert.IsNull(missing);
    }

    [TestMethod]
    public void TryGetEdge_DuplicateIdsAreAmbiguous()
    {
        var input = NodeInput.Many(new[] { Arrival(null, 4, "x"), Arrival(null, 4, "y") });

        Assert.IsFalse(input.TryGetEdge(4, out var value));
        Assert.IsNull(value);
    }

    [TestMethod]
    public void Arrival_RoundTripsTokenIterationAndBackEdge()
    {
        var source = new ProbeNode("loop");
        var token = new WorkflowToken(11, 3, 2, 0, 42, source);
        var arrival = new InputArrival(source, 42, "loop.edge", "payload", token, 2, true);
        var input = NodeInput.Single(arrival);
        var seen = input.Arrivals[0];

        Assert.AreEqual(source, seen.Source);
        Assert.AreEqual(42, seen.EdgeId);
        Assert.AreEqual("loop.edge", seen.EdgeKey);
        Assert.AreEqual("payload", seen.Value);
        Assert.AreEqual(token, seen.Token);
        Assert.AreEqual(2, seen.Iteration);
        Assert.IsTrue(seen.IsBackEdge);
    }

    [TestMethod]
    public void DefaultArrival_IsAnEmptyEntrySeed()
    {
        var arrival = default(InputArrival);

        Assert.IsNull(arrival.Source);
        Assert.AreEqual(0, arrival.EdgeId);
        Assert.AreEqual(string.Empty, arrival.EdgeKey);
        Assert.IsFalse(arrival.IsBackEdge);
        Assert.IsNull(arrival.Token);
        Assert.AreEqual(default(InputArrival), new InputArrival(), "the constructor's defaults match the empty state");
    }

    [TestMethod]
    public void Activation_RoundTrips()
    {
        var mask = new ActivationMask(3);
        mask.Set(0);
        mask.Set(2);
        var input = new NodeInput { Activation = mask };

        Assert.AreSame(mask, input.Activation);
        Assert.AreEqual(2, input.Activation.Count);
        Assert.IsTrue(input.Activation.IsSet(2));
    }

    [TestMethod]
    public void DefaultActivation_IsEmpty()
    {
        Assert.AreSame(ActivationMask.Empty, NodeInput.Empty.Activation);
        Assert.AreEqual(0, NodeInput.Empty.Activation.Count);
    }

    [TestMethod]
    public void SingleArrivals_AreImmutableAndDoNotAllocateOnRead()
    {
        var input = NodeInput.Single(Arrival(null, 1, "a"));

        Assert.AreSame(input.Arrivals, input.Arrivals, "reading Arrivals must not allocate a new list");
        Assert.IsFalse(input.Arrivals is IList<InputArrival>, "the singleton list exposes no mutable interface");
    }
}
