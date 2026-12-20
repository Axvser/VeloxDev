using VeloxDev.AI;
using VeloxDev.AI.Pipelines;

namespace VeloxDev.Extensions.Test.Agent.Pipelines;

/// <summary>
/// Coverage for how the transcript renders itself. The markdown is not an internal detail — a demo binds it
/// straight to a Markdown control — and the reasoning in it has to arrive as a block of its own rather than
/// as the answer's shape under a different label.
/// <para>
/// The fence is the part worth guarding. CommonMark closes a fenced block at the first line whose backtick
/// run is at least as long as the opener's, and a model thinking about code writes backtick runs constantly.
/// A fixed three-backtick fence would be closed from inside, and the rest of the conversation — answer, tool
/// calls, everything — would be swallowed into the code block.
/// </para>
/// </summary>
[TestClass]
public class AgentTranscriptTests
{
    [TestMethod]
    public void Reasoning_IsWrappedInAFence_NotRenderedAsTheAnswersShape()
    {
        var transcript = new AgentTranscript();

        transcript.AddUser("把 Ticker 右移 120 像素");
        transcript.AppendReasoning("先看一下拓扑。");
        transcript.AppendAnswer("我把 Ticker 右移了。");

        var markdown = transcript.ToMarkdown();

        StringAssert.Contains(markdown, "```thinking\n先看一下拓扑。\n```",
            "the thinking must arrive as a fenced block, not as a bold paragraph shaped like the answer");
        StringAssert.Contains(markdown, "**思考：**\n\n```thinking",
            "the label stays above the fence — inside it, it would be read as code");
    }

    [TestMethod]
    public void ReasoningFence_OutgrowsEveryBacktickRunInTheBody()
    {
        // The defect this guards: a fixed fence is closed by the first backtick run the model writes, and
        // everything after it is rendered as code.
        var transcript = new AgentTranscript();

        transcript.AppendReasoning("先写 ``` 这样的围栏。");
        transcript.AppendAnswer("结论在后面。");

        var markdown = transcript.ToMarkdown(new AgentMarkdownOptions { ReasoningHeading = null });

        StringAssert.Contains(markdown, "````thinking\n先写 ``` 这样的围栏。\n````",
            "the opener must outgrow the run inside the body, and the closer must match it");
        StringAssert.EndsWith(markdown, "结论在后面。",
            "nothing after the thinking may be swallowed into the code block");
    }

    [TestMethod]
    public void EmptyReasoning_StillProducesAWellFormedFence()
    {
        // AgentTranscriptEntry.Reasoning() is public, so a host can hand the transcript an empty one. The
        // rendering must not gain a blank line inside the block or leave the opener unclosed.
        var transcript = new AgentTranscript();

        transcript.AppendReasoning(string.Empty);

        Assert.AreEqual("```thinking\n```", transcript.ToMarkdown(new AgentMarkdownOptions { ReasoningHeading = null }));
    }

    [TestMethod]
    public void MarkdownOptions_Null_IsTheShippedShape()
    {
        var transcript = new AgentTranscript();

        transcript.AddUser("做点事");
        transcript.AppendReasoning("想一下。");
        transcript.AppendAnswer("好了。");
        transcript.AddToolCall("ListNodes", "{}", AgentToolOutcome.Succeeded);

        Assert.AreEqual(transcript.ToMarkdown(), transcript.ToMarkdown(null),
            "passing nothing must render exactly what the parameterless call renders");
    }

    [TestMethod]
    public void MarkdownOptions_ReasoningFence_IsWhatTheHostAsksFor()
    {
        // The escape hatch: a control that does not know the default's language can be handed one it does.
        var transcript = new AgentTranscript();
        transcript.AppendReasoning("想一下。");

        var markdown = transcript.ToMarkdown(new AgentMarkdownOptions { ReasoningFence = "reasoning" });

        StringAssert.Contains(markdown, "```reasoning");
        Assert.DoesNotContain("```thinking", markdown, "the default language must not survive an explicit one");
    }

    [TestMethod]
    public void MarkdownOptions_WithoutAHeading_EmitsTheBareFence()
    {
        var transcript = new AgentTranscript();
        transcript.AppendReasoning("想一下。");

        var markdown = transcript.ToMarkdown(new AgentMarkdownOptions { ReasoningHeading = null });

        StringAssert.Contains(markdown, "```thinking");
        Assert.DoesNotContain("**思考：**", markdown, "a null label means no label, not the default one");
    }

    [TestMethod]
    public void MarkdownOptions_EmptyInfoString_TurnsTheFenceOff()
    {
        var transcript = new AgentTranscript();
        transcript.AppendReasoning("想一下。");

        var markdown = transcript.ToMarkdown(new AgentMarkdownOptions { ReasoningFence = "" });

        StringAssert.Contains(markdown, "**思考：**\n\n想一下。", "an empty info string restores the shape the fence replaced");
        Assert.DoesNotContain("```", markdown);
    }

    [TestMethod]
    public void MarkdownOptions_ABacktickInTheInfoString_DoesNotBreakTheOpeningFence()
    {
        // A backtick in the info string would merge with the fence and lengthen the opening run past the
        // closer's, leaving the block open for the whole rest of the document. It is dropped instead.
        var transcript = new AgentTranscript();
        transcript.AppendReasoning("想一下。");

        var lines = transcript.ToMarkdown(new AgentMarkdownOptions { ReasoningFence = "thin`king", ReasoningHeading = null })
            .Split('\n');

        Assert.AreEqual("```thinking", lines[0]);
        Assert.AreEqual("```", lines[^1]);
    }

    [TestMethod]
    public void ChatFences_RenderReasoningAsACollapsiblePanel()
    {
        // The panel replaces both the heading and the code block: its label and badge carry what the
        // heading and the fence's language used to say.
        var transcript = new AgentTranscript();

        transcript.AddUser("把 Ticker 右移 120 像素");
        transcript.AppendReasoning("先看一下拓扑。");
        transcript.AppendAnswer("我把 Ticker 右移了。");

        var markdown = transcript.ToMarkdown(new AgentMarkdownOptions { ChatFences = true });

        StringAssert.Contains(markdown,
            "```chat[思考][done]\n先看一下拓扑。\n```",
            "a closed reasoning entry shows a check, not a frozen spinner");
        Assert.DoesNotContain("**思考：**", markdown, "the panel's label replaces the heading");
        Assert.DoesNotContain("```thinking\n", markdown, "the panel replaces the fenced code block");
    }

    [TestMethod]
    public void ChatFences_KeepTheOpenReasoningPanelLive()
    {
        // While the reasoning is still the entry being written to, the badge spins; once the answer or a
        // tool call closes it, it freezes. The transcript's Open entry is the only thing that knows.
        var transcript = new AgentTranscript();

        transcript.AppendReasoning("先看一下拓扑。");

        var markdown = transcript.ToMarkdown(new AgentMarkdownOptions { ChatFences = true });

        StringAssert.Contains(markdown, "```chat[思考中][thinking]\n先看一下拓扑。\n```");
    }

    [TestMethod]
    public void ChatFences_OutgrowFencesInsideThePanelBody()
    {
        // The body is rendered as Markdown, so a code fence written by the model is inside it. The outer
        // fence has to outgrow that run or the panel is closed from within.
        var transcript = new AgentTranscript();

        transcript.AppendReasoning("先写 ``` 这样的围栏。");
        transcript.AppendAnswer("结论在后面。");

        var markdown = transcript.ToMarkdown(new AgentMarkdownOptions { ChatFences = true });

        StringAssert.Contains(markdown, "````chat[思考][done]\n先写 ``` 这样的围栏。\n````");
        StringAssert.EndsWith(markdown, "结论在后面。",
            "nothing after the panel may be swallowed into it");
    }

    [TestMethod]
    public void ChatFences_RenderEachToolCallAsItsOwnPanel_CarryingThePayload()
    {
        // One panel per call, not one block for the run: the payload is the reason a panel folds at all.
        var transcript = new AgentTranscript();

        transcript.AddUser("做点事");
        transcript.AppendAnswer("好的。");
        transcript.AddToolCall("ListNodes", """{"status":"ok","nodes":3}""", AgentToolOutcome.Succeeded);
        transcript.AddToolCall("Broken", "boom", AgentToolOutcome.Failed);

        var markdown = transcript.ToMarkdown(new AgentMarkdownOptions { ChatFences = true });

        StringAssert.Contains(markdown,
            "````chat[工具 ListNodes · Succeeded][done]\n```json\n{\"status\":\"ok\",\"nodes\":3}\n```\n````");
        StringAssert.Contains(markdown,
            "````chat[工具 Broken · Failed][error]\n```\nboom\n```\n````");
        Assert.DoesNotContain("**工具调用：**", markdown, "the panels replace the run's bullet list");
    }

    [TestMethod]
    public void ChatFences_TruncateALongToolPayload()
    {
        // A streamed answer rebuilds the whole document, so an unbounded payload would be re-sent on every
        // fragment. The cap belongs to the host; the panel says the result was longer.
        var transcript = new AgentTranscript();

        transcript.AddToolCall("Big", new string('x', 100), AgentToolOutcome.Succeeded);

        var markdown = transcript.ToMarkdown(new AgentMarkdownOptions
        {
            ChatFences = true,
            ToolDetailLimit = 10,
        });

        StringAssert.Contains(markdown, "结果已截断（共 100 字符）");
        Assert.DoesNotContain(new string('x', 11), markdown, "the payload must stop at the limit");
    }

    /// <summary>
    /// A stored transcript is a display record: every field a host renders has to survive the document,
    /// including the tool's raw payload and its outcome. Restoring must not reopen a streaming entry — the
    /// next turn's first fragment belongs to a new entry.
    /// </summary>
    [TestMethod]
    public void ToJson_Restore_RoundTripsEveryField()
    {
        var transcript = new AgentTranscript();
        transcript.AddUser("hi");
        transcript.AppendAnswer("hello ");
        transcript.AppendAnswer("there");
        transcript.AddToolCall("ListNodes", """{"status":"ok"}""", AgentToolOutcome.Succeeded);
        transcript.AddError("boom");

        var restored = new AgentTranscript();
        restored.Restore(transcript.ToJson());

        Assert.HasCount(4, restored.Entries);
        Assert.IsNull(restored.Open, "a restored transcript has no open entry");
        Assert.AreEqual(AgentTranscriptRole.User, restored.Entries[0].Role);
        Assert.AreEqual("hi", restored.Entries[0].Text);
        Assert.AreEqual("hello there", restored.Entries[1].Text);
        Assert.AreEqual("ListNodes", restored.Entries[2].ToolName);
        Assert.AreEqual("""{"status":"ok"}""", restored.Entries[2].Detail);
        Assert.AreEqual(AgentToolOutcome.Succeeded, restored.Entries[2].Outcome);
        Assert.AreEqual(AgentTranscriptRole.Error, restored.Entries[3].Role);
        Assert.AreEqual(transcript.Entries[0].Timestamp, restored.Entries[0].Timestamp,
            "timestamps survive to the tick, or a host's ordering by time would drift");
    }
}
