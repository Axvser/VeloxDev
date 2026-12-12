using Microsoft.Extensions.AI;
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Demo.DependencyInjection;

/// <summary>
/// Repairs DeepSeek's native DSML tool-call envelope when the provider writes it into the answer text
/// instead of returning structured tool calls.
/// </summary>
/// <param name="inner">The provider client to wrap.</param>
/// <remarks>
/// This is a demo-side workaround for one provider's degraded output, not a framework capability: the
/// library wraps the provider with the session interceptor only, and this client sits inside that wrapper.
/// The repair has to be below the framework's function-invocation loop, otherwise the call it produces is
/// never executed.
/// </remarks>
public sealed class DsmlToolCallRepairChatClient(IChatClient inner) : DelegatingChatClient(inner)
{
    /// <inheritdoc />
    public override async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var response = await base
            .GetResponseAsync(DsmlToolCallRepair.SanitizeHistory(messages), options, cancellationToken)
            .ConfigureAwait(false);
        return DsmlToolCallRepair.RepairResponse(response);
    }

    /// <inheritdoc />
    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var repair = new DsmlToolCallRepair.StreamState();

        await foreach (var update in base
            .GetStreamingResponseAsync(DsmlToolCallRepair.SanitizeHistory(messages), options, cancellationToken)
            .WithCancellation(cancellationToken)
            .ConfigureAwait(false))
        {
            foreach (var repaired in repair.Process(update))
                yield return repaired;
        }

        foreach (var repaired in repair.Flush())
            yield return repaired;
    }
}

// 识别并重写 DSML 信封。信封的形状（DeepSeek V4 的降级输出）：
//   <｜｜DSML｜｜ calls>
//   <｜｜DSML｜｜ invoke name="GetCompiledRunStatus">
//   <｜｜DSML｜｜ parameter name="handle" string="true">run-4</｜｜DSML｜｜ parameter>
//   </｜｜DSML｜｜ invoke>
//   </｜｜DSML｜｜ calls>
// 这里刻意不按 XML 解析：模型偶尔漏掉空格或写错闭合，漏一次整轮就没有工具可调。
internal static class DsmlToolCallRepair
{
    private const char FullwidthBar = '｜';
    private const string NameToken = "DSML";

    private const string MarkerPrefix = "｜｜DSML｜｜";

    // 一个信封不该超过这个长度；超过仍没闭合就当作正文，避免坏标记把缓冲区一直撑大。
    private const int MaxHeldChars = 256 * 1024;

    private static readonly char[] AttributeQuotes = ['"', '\'', '“', '”', '‘', '’'];

    private const string MissingResultText =
        "Error: this tool call was not completed in an earlier turn; treat it as failed and continue.";

    // DeepSeek 要求每条 assistant tool_calls 后面都有对应的 tool 消息。中途取消、未知工具或不支持调用的
    // 工具都可能留下孤儿调用；下轮请求因此 400。这里在发出去之前给每个孤儿补一条失败结果。
    internal static IReadOnlyList<ChatMessage> SanitizeHistory(IEnumerable<ChatMessage> messages)
    {
        var list = messages as IReadOnlyList<ChatMessage> ?? [.. messages];
        Dictionary<int, List<string>>? missing = null;

        for (var i = 0; i < list.Count; i++)
        {
            var message = list[i];
            if (message.Role != ChatRole.Assistant) continue;

            var calls = message.Contents
                .OfType<FunctionCallContent>()
                .Where(c => !string.IsNullOrEmpty(c.CallId))
                .ToList();
            if (calls.Count == 0) continue;

            var end = i + 1;
            var results = new HashSet<string>(StringComparer.Ordinal);
            while (end < list.Count && list[end].Role == ChatRole.Tool)
            {
                foreach (var result in list[end].Contents.OfType<FunctionResultContent>())
                    if (!string.IsNullOrEmpty(result.CallId)) results.Add(result.CallId);
                end++;
            }

            var absent = calls
                .Select(c => c.CallId!)
                .Where(id => !results.Contains(id))
                .ToList();
            if (absent.Count > 0)
                (missing ??= [])[end] = absent;
        }

        if (missing is null) return list;

        var patched = new List<ChatMessage>(list.Count + missing.Values.Sum(v => v.Count));
        for (var i = 0; i <= list.Count; i++)
        {
            if (missing.TryGetValue(i, out var absent))
            {
                foreach (var callId in absent)
                    patched.Add(new ChatMessage(
                        ChatRole.Tool, [new FunctionResultContent(callId, MissingResultText)]));
            }

            if (i < list.Count) patched.Add(list[i]);
        }

        return patched;
    }

    // 把一个响应里所有正文信封改写成结构化调用。
    internal static ChatResponse RepairResponse(ChatResponse response)
    {
        foreach (var message in response.Messages)
        {
            if (message.Contents.Count == 0) continue;

            // 思考和正文各有一个缓冲区：DSML 可能落在任一侧，混在一起会把两种内容拼错。
            var textPending = new StringBuilder();
            var reasoningPending = new StringBuilder();
            var rewritten = new List<AIContent>(message.Contents.Count);
            var changed = false;

            foreach (var content in message.Contents)
            {
                if (content is TextContent text && !string.IsNullOrEmpty(text.Text))
                {
                    textPending.Append(text.Text);
                    continue;
                }

                if (content is TextReasoningContent reasoning && !string.IsNullOrEmpty(reasoning.Text))
                {
                    reasoningPending.Append(reasoning.Text);
                    continue;
                }

                changed |= Drain(reasoningPending, atEnd: false, rewritten, reasoning: true);
                changed |= Drain(textPending, atEnd: false, rewritten, reasoning: false);
                rewritten.Add(content);
            }

            changed |= Drain(reasoningPending, atEnd: true, rewritten, reasoning: true);
            changed |= Drain(textPending, atEnd: true, rewritten, reasoning: false);
            if (changed) message.Contents = rewritten;
        }

        return response;
    }

    // 把完整信封从缓冲区移到输出；返回是否发生过改写。
    private static bool Drain(StringBuilder pending, bool atEnd, List<AIContent> output, bool reasoning)
    {
        if (pending.Length == 0) return false;

        var changed = false;

        AIContent Text(string value) => reasoning
            ? new TextReasoningContent(value)
            : new TextContent(value);

        while (pending.Length > 0)
        {
            var text = pending.ToString();
            if (!TryFindToken(text, 0, out var token))
            {
                if (atEnd)
                {
                    output.Add(Text(text));
                    pending.Clear();
                    break;
                }

                var keep = PartialMarkerLength(text);
                if (keep >= pending.Length) break;

                if (keep == 0)
                {
                    output.Add(Text(text));
                }
                else
                {
                    output.Add(Text(text.Substring(0, text.Length - keep)));
                }

                pending.Clear();
                if (keep > 0) pending.Append(text.Substring(text.Length - keep));
                break;
            }

            if (token.Index > 0)
            {
                output.Add(Text(text.Substring(0, token.Index)));
                pending.Remove(0, token.Index);
                continue;
            }

            // 只认 calls / invoke；别的东西当正文，免得把模型写的普通尖括号文本吃掉。
            if (token.Closing || (token.Name != "calls" && token.Name != "invoke"))
            {
                output.Add(Text(text.Substring(0, token.End)));
                pending.Remove(0, token.End);
                changed = true;
                continue;
            }

            if (!TryParseEnvelope(text, token, atEnd, out var envelopeEnd, out var calls))
            {
                if (!atEnd)
                {
                    // 信封还没收全，等下一段。超过上限就放弃，按正文交出去。
                    if (pending.Length <= MaxHeldChars) break;

                    output.Add(Text(text));
                    pending.Clear();
                    break;
                }

                // 流结束时仍不完整：整段信封没有可执行的调用，丢掉比把标记显示给用户好。
                pending.Clear();
                changed = true;
                break;
            }

            output.AddRange(calls);
            pending.Remove(0, envelopeEnd);
            changed = true;
        }

        return changed;
    }

    private static bool TryParseEnvelope(
        string text, Token first, bool allowUnterminated, out int end, out List<FunctionCallContent> calls)
    {
        calls = [];
        end = first.End;

        if (string.Equals(first.Name, "invoke", StringComparison.OrdinalIgnoreCase))
        {
            if (!TryParseInvoke(text, first, out var invokeEnd, out var call)) return false;
            calls.Add(call);
            end = invokeEnd;
            return true;
        }

        var position = first.End;
        while (true)
        {
            if (!TryFindToken(text, position, out var token))
            {
                // calls 没收全，但里面已经有完整 invoke：流结束时仍把它们交出去，
                // 否则这一轮只剩一段被吞掉的思考，助手气泡是空的。
                if (allowUnterminated && calls.Count > 0)
                {
                    end = text.Length;
                    return true;
                }

                return false;
            }

            if (token.Closing)
            {
                if (string.Equals(token.Name, "calls", StringComparison.OrdinalIgnoreCase))
                {
                    end = token.End;
                    return true;
                }

                // 不该出现的闭合：跳过，继续找。
                position = token.End;
                continue;
            }

            if (string.Equals(token.Name, "invoke", StringComparison.OrdinalIgnoreCase))
            {
                if (!TryParseInvoke(text, token, out var invokeEnd, out var call))
                {
                    if (allowUnterminated && calls.Count > 0)
                    {
                        end = text.Length;
                        return true;
                    }

                    return false;
                }

                calls.Add(call);
                position = invokeEnd;
                continue;
            }

            position = token.End;
        }
    }

    private static bool TryParseInvoke(string text, Token open, out int end, out FunctionCallContent call)
    {
        call = null!;
        end = open.End;

        var attributes = ParseAttributes(text, open.NameEnd, out var invokeBodyStart);
        if (!attributes.TryGetValue("name", out var name) || string.IsNullOrWhiteSpace(name))
            return false;

        var arguments = new Dictionary<string, object?>(StringComparer.Ordinal);
        var position = invokeBodyStart;

        while (true)
        {
            if (!TryFindToken(text, position, out var token))
                return false;

            if (token.Closing)
            {
                if (string.Equals(token.Name, "invoke", StringComparison.OrdinalIgnoreCase))
                {
                    end = token.End;
                    call = new FunctionCallContent(
                        "dsml-" + Guid.NewGuid().ToString("N"), name, arguments.Count == 0 ? null : arguments);
                    return true;
                }

                position = token.End;
                continue;
            }

            if (!string.Equals(token.Name, "parameter", StringComparison.OrdinalIgnoreCase))
            {
                position = token.End;
                continue;
            }

            var parameterAttributes = ParseAttributes(text, token.NameEnd, out var closeBracket);
            if (!TryFindClose(text, closeBracket, "parameter", out var closeStart, out var closeEnd))
                return false;

            var parameterName = parameterAttributes.TryGetValue("name", out var parsedName) ? parsedName : null;
            if (parameterName is { Length: > 0 })
            {
                var raw = text.Substring(closeBracket, closeStart - closeBracket);
                parameterAttributes.TryGetValue("string", out var stringFlag);
                arguments[parameterName] = ConvertValue(raw, stringFlag);
            }

            position = closeEnd;
        }
    }

    private static object? ConvertValue(string raw, string? stringFlag)
    {
        if (string.Equals(stringFlag, "true", StringComparison.OrdinalIgnoreCase))
            return raw;

        var trimmed = raw.Trim();
        if (trimmed.Length == 0) return raw;

        try
        {
            using var document = JsonDocument.Parse(trimmed, new JsonDocumentOptions { MaxDepth = 1024 });
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return raw;
        }
    }

    // ── Token scanning ───────────────────────────────────────────────────────

    private readonly struct Token
    {
        internal Token(int index, int nameEnd, int end, string name, bool closing)
        {
            Index = index;
            NameEnd = nameEnd;
            End = end;
            Name = name;
            Closing = closing;
        }

        internal int Index { get; }

        // 标签名之后、属性之前。
        internal int NameEnd { get; }

        // 开标签 '>' 之后。
        internal int End { get; }

        internal string Name { get; }

        internal bool Closing { get; }
    }

    // 找下一个 <｜｜DSML｜｜ name ...> 或 </｜｜DSML｜｜ name>。属性留给调用方按需解析。
    private static bool TryFindToken(string text, int from, out Token token)
    {
        token = default;

        for (var i = from; i < text.Length; i++)
        {
            if (text[i] != '<') continue;

            var cursor = i + 1;
            while (cursor < text.Length && char.IsWhiteSpace(text[cursor])) cursor++;

            var closing = cursor < text.Length && text[cursor] == '/';
            if (closing)
            {
                cursor++;
                while (cursor < text.Length && char.IsWhiteSpace(text[cursor])) cursor++;
            }

            if (!TryConsumeMarker(text, ref cursor)) continue;

            while (cursor < text.Length && char.IsWhiteSpace(text[cursor])) cursor++;

            var nameStart = cursor;
            while (cursor < text.Length && (char.IsLetterOrDigit(text[cursor]) || text[cursor] == '_'))
                cursor++;

            if (cursor == nameStart) continue;

            var nameEnd = cursor;
            var name = text.Substring(nameStart, nameEnd - nameStart);
            while (cursor < text.Length && text[cursor] != '>') cursor++;
            if (cursor >= text.Length) continue; // 还没收到 '>'：不是完整 token

            token = new Token(i, nameEnd, cursor + 1, name, closing);
            return true;
        }

        return false;
    }

    private static bool TryFindClose(
        string text, int from, string name, out int closeStart, out int closeEnd)
    {
        closeStart = closeEnd = 0;

        for (var i = from; i < text.Length; i++)
        {
            if (text[i] != '<') continue;

            var cursor = i + 1;
            while (cursor < text.Length && char.IsWhiteSpace(text[cursor])) cursor++;
            if (cursor >= text.Length || text[cursor] != '/') continue;

            cursor++;
            while (cursor < text.Length && char.IsWhiteSpace(text[cursor])) cursor++;
            if (!TryConsumeMarker(text, ref cursor)) continue;

            while (cursor < text.Length && char.IsWhiteSpace(text[cursor])) cursor++;
            if (cursor + name.Length > text.Length) continue;
            if (!string.Equals(text.Substring(cursor, name.Length), name, StringComparison.OrdinalIgnoreCase))
                continue;

            cursor += name.Length;
            while (cursor < text.Length && char.IsWhiteSpace(text[cursor])) cursor++;
            if (cursor >= text.Length || text[cursor] != '>') continue;

            closeStart = i;
            closeEnd = cursor + 1;
            return true;
        }

        return false;
    }

    private static bool TryConsumeMarker(string text, ref int cursor)
    {
        if (cursor + 1 >= text.Length) return false;

        var bar = text[cursor];
        if (bar != FullwidthBar && bar != '|') return false;
        if (text[cursor + 1] != bar) return false;
        cursor += 2;

        if (cursor + NameToken.Length + 2 > text.Length) return false;
        if (!string.Equals(text.Substring(cursor, NameToken.Length), NameToken, StringComparison.OrdinalIgnoreCase))
            return false;
        cursor += NameToken.Length;

        if (text[cursor] != bar || text[cursor + 1] != bar) return false;
        cursor += 2;
        return true;
    }

    private static Dictionary<string, string> ParseAttributes(string text, int from, out int contentStart)
    {
        var attributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var cursor = from;

        while (cursor < text.Length)
        {
            while (cursor < text.Length && char.IsWhiteSpace(text[cursor])) cursor++;
            if (cursor >= text.Length || text[cursor] == '>') break;

            var nameStart = cursor;
            while (cursor < text.Length && !char.IsWhiteSpace(text[cursor]) &&
                   text[cursor] != '=' && text[cursor] != '>')
                cursor++;

            if (cursor == nameStart)
            {
                cursor++;
                continue;
            }

            var name = text.Substring(nameStart, cursor - nameStart);

            while (cursor < text.Length && char.IsWhiteSpace(text[cursor])) cursor++;
            if (cursor >= text.Length || text[cursor] != '=')
            {
                attributes[name] = string.Empty;
                continue;
            }

            cursor++;
            while (cursor < text.Length && char.IsWhiteSpace(text[cursor])) cursor++;

            if (cursor < text.Length && Array.IndexOf(AttributeQuotes, text[cursor]) >= 0)
            {
                var quote = text[cursor];
                cursor++;
                var valueStart = cursor;
                while (cursor < text.Length && text[cursor] != quote) cursor++;

                attributes[name] = text.Substring(valueStart, Math.Min(cursor, text.Length) - valueStart);
                if (cursor < text.Length) cursor++;
            }
            else
            {
                var valueStart = cursor;
                while (cursor < text.Length && !char.IsWhiteSpace(text[cursor]) && text[cursor] != '>')
                    cursor++;

                attributes[name] = text.Substring(valueStart, cursor - valueStart);
            }
        }

        contentStart = cursor < text.Length && text[cursor] == '>' ? cursor + 1 : cursor;
        return attributes;
    }

    // 缓冲区尾部若可能是标记的开头，先扣住，等下一段再判断。否则正常文本会晚一个片段才显示。
    private static int PartialMarkerLength(string text)
    {
        var from = Math.Max(0, text.Length - 64);
        for (var i = from; i < text.Length; i++)
        {
            if (text[i] != '<') continue;

            var suffix = text.Substring(i);
            if (suffix.IndexOf('>') >= 0) continue;
            if (CouldBeMarkerPrefix(suffix)) return suffix.Length;
        }

        return 0;
    }

    private static bool CouldBeMarkerPrefix(string suffix)
    {
        var cursor = 1; // '<'
        while (cursor < suffix.Length && char.IsWhiteSpace(suffix[cursor])) cursor++;
        if (cursor < suffix.Length && suffix[cursor] == '/')
        {
            cursor++;
            while (cursor < suffix.Length && char.IsWhiteSpace(suffix[cursor])) cursor++;
        }

        var index = 0;

        while (index < MarkerPrefix.Length && cursor < suffix.Length)
        {
            var current = suffix[cursor];
            var wanted = MarkerPrefix[index];
            var matches = wanted == FullwidthBar ? current is FullwidthBar or '|' : char.ToUpperInvariant(current) == wanted;
            if (!matches) return false;

            cursor++;
            index++;
        }

        // 标记已经完整、后面的属性还没收全（调用方已确认整段没有 '>'）：也要扣住。
        if (index == MarkerPrefix.Length) return true;

        return cursor == suffix.Length;
    }

    // ── Streaming ────────────────────────────────────────────────────────────

    internal sealed class StreamState
    {
        private readonly StringBuilder _pending = new();
        private readonly StringBuilder _reasoningPending = new();
        private ChatResponseUpdate? _last;

        internal IReadOnlyList<ChatResponseUpdate> Process(ChatResponseUpdate update)
        {
            _last = update;

            var output = new List<ChatResponseUpdate>(2);
            var nonText = new List<AIContent>(update.Contents.Count);

            foreach (var content in update.Contents)
            {
                if (content is TextContent text && !string.IsNullOrEmpty(text.Text))
                    _pending.Append(text.Text);
                else if (content is TextReasoningContent reasoning && !string.IsNullOrEmpty(reasoning.Text))
                    _reasoningPending.Append(reasoning.Text);
                else
                    nonText.Add(content);
            }

            if (_reasoningPending.Length > 0)
            {
                var drained = new List<AIContent>();
                Drain(_reasoningPending, atEnd: false, drained, reasoning: true);
                if (drained.Count > 0) output.Add(Clone(update, drained));
            }

            if (_pending.Length > 0)
            {
                var drained = new List<AIContent>();
                Drain(_pending, atEnd: false, drained, reasoning: false);
                if (drained.Count > 0) output.Add(Clone(update, drained));
            }

            if (nonText.Count > 0)
                output.Add(Clone(update, nonText));

            // 空更新也要转出去：FinishReason / Usage 之类的元数据挂在这种片段上。
            if (output.Count == 0 && update.Contents.Count == 0)
                output.Add(Clone(update, Array.Empty<AIContent>()));

            return output;
        }

        internal IReadOnlyList<ChatResponseUpdate> Flush()
        {
            if (_pending.Length == 0 && _reasoningPending.Length == 0)
                return Array.Empty<ChatResponseUpdate>();

            var drained = new List<AIContent>();
            Drain(_reasoningPending, atEnd: true, drained, reasoning: true);
            Drain(_pending, atEnd: true, drained, reasoning: false);
            if (drained.Count == 0) return Array.Empty<ChatResponseUpdate>();

            var template = _last ?? new ChatResponseUpdate(ChatRole.Assistant, Array.Empty<AIContent>());
            return [Clone(template, drained)];
        }
    }

    private static ChatResponseUpdate Clone(ChatResponseUpdate source, IList<AIContent> contents)
    {
        if (source is null) throw new ArgumentNullException(nameof(source));
        return new ChatResponseUpdate
        {
            AuthorName = source.AuthorName,
            Role = source.Role,
            Contents = contents,
            RawRepresentation = source.RawRepresentation,
            AdditionalProperties = source.AdditionalProperties,
            ResponseId = source.ResponseId,
            MessageId = source.MessageId,
            ConversationId = source.ConversationId,
            CreatedAt = source.CreatedAt,
            FinishReason = source.FinishReason,
            ModelId = source.ModelId,
            ContinuationToken = source.ContinuationToken,
        };
    }
}
