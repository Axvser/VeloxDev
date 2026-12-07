using VeloxDev.Cli.Tasks;

namespace VeloxDev.Cli.Test;

[TestClass]
public class TaskIdTests
{
    [TestMethod]
    public void GeneratesUniqueLowercaseUuidv7Values()
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < 10_000; i++)
        {
            var id = TaskId.NewId();
            Assert.AreEqual(36, id.Length);
            Assert.AreEqual(id.ToLowerInvariant(), id);
            Assert.AreEqual('7', id[14], "UUID version nibble");
            Assert.IsTrue(id[19] is '8' or '9' or 'a' or 'b', "RFC 4122 variant");
            Assert.IsTrue(ids.Add(id), "duplicate id generated");
        }
    }

    [TestMethod]
    public void RejectsUnsafeOrUppercaseIds()
    {
        var id = TaskId.NewId();
        Assert.IsTrue(TaskId.IsValid(id));
        Assert.AreEqual(id, TaskId.Normalize("  " + id.ToUpperInvariant() + "  "));
        Assert.IsFalse(TaskId.IsValid(id.ToUpperInvariant()));
        Assert.IsFalse(TaskId.IsValid("../" + id));
        Assert.IsFalse(TaskId.IsValid(id + "/x"));
        Assert.IsFalse(TaskId.IsValid(""));
        Assert.ThrowsExactly<ArgumentException>(() => TaskId.Normalize("not-an-id"));
    }
}
