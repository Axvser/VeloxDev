using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using VeloxDev.AI.MCP;

namespace VeloxDev.Extensions.Test.Agent.Mcp;

/// <summary>
/// An MCP tool's clean result arrives as <see cref="AIContent"/> / <see cref="AIContent"/>[]; stringifying the
/// array yields its type name, which is what the model and the transcript would otherwise read.
/// </summary>
[TestClass]
public sealed class McpContentTextTests
{
    [TestMethod]
    public void TextContent_BecomesItsText()
        => Assert.AreEqual("hello", McpContentText.Normalize(new TextContent("hello")));

    [TestMethod]
    public void TextContents_AreJoined()
    {
        var result = McpContentText.Normalize(
            new AIContent[] { new TextContent("first"), new TextContent("second") });

        Assert.AreEqual("first\n\nsecond", result);
    }

    [TestMethod]
    public void NonTextContent_IsReportedByTypeAndSize()
    {
        var result = McpContentText.Normalize(new AIContent[]
        {
            new TextContent("caption"),
            new DataContent(new byte[] { 1, 2, 3 }, "image/png"),
        });

        var text = (string)result!;
        StringAssert.Contains(text, "caption");
        StringAssert.Contains(text, "image/png");
        StringAssert.Contains(text, "3 bytes");
    }

    [TestMethod]
    public void APlainString_IsUnchanged()
        => Assert.AreEqual("plain", McpContentText.Normalize("plain"));

    [TestMethod]
    public void AJsonElement_KeepsItsRawText()
    {
        var element = JsonDocument.Parse("""{"isError":true}""").RootElement;
        Assert.AreEqual("""{"isError":true}""", McpContentText.Normalize(element));
    }
}
