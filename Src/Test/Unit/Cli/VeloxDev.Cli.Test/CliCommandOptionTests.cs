namespace VeloxDev.Cli.Test;

[TestClass]
public class CliCommandOptionTests
{
    [TestMethod]
    public void ParsesAndNormalizesAllowedCommandsOnce()
    {
        var options = CliOptions.Parse(
            ["mcp", "--archive", "a.json", "--allow-command", "Mark", "--allow-command", "MarkCommand"]);

        CollectionAssert.AreEqual(new[] { "MarkCommand" }, options.AllowedCommands);
    }

    [TestMethod]
    public void RejectsAllowCommandOutsideMcp()
    {
        Assert.ThrowsExactly<CliUsageException>(() => CliOptions.Parse(
            ["run", "--archive", "a.json", "--start", "0", "--allow-command", "Mark"]));
    }

    [TestMethod]
    public void ReadsAllowedCommandsFromTheManifest()
    {
        using var fixture = new TestArchive();
        var path = fixture.WriteRaw("{}");
        fixture.WriteManifest("""
            { "allowedCommands": [ "Mark", "MarkCommand", "Reset" ] }
            """);

        var archive = WorkflowArchive.Load(path);

        CollectionAssert.AreEqual(
            new[] { "MarkCommand", "ResetCommand" },
            archive.ManifestAllowedCommands.ToList());
    }

    [TestMethod]
    public void RejectsANonArrayAllowedCommandsManifest()
    {
        using var fixture = new TestArchive();
        var path = fixture.WriteRaw("{}");
        fixture.WriteManifest("""{ "allowedCommands": "Mark" }""");

        Assert.ThrowsExactly<InvalidDataException>(() => WorkflowArchive.Load(path));
    }
}
