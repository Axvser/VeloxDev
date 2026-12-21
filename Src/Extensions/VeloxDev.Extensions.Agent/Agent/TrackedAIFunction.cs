using Microsoft.Extensions.AI;
using VeloxDev.Serialization;
using System;
using System.Diagnostics;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.AI.Pipelines;
using VeloxDev.AI.Safety;
using VeloxDev.AI.Tools;

namespace VeloxDev.AI;

/// <summary>
/// Wraps an <see cref="AIFunction"/> so that its call is marshalled onto the host's thread, gated by
/// <see cref="ToolPipeline"/>, classified into an <see cref="AgentToolOutcome"/>, and reported to the pipeline.
/// </summary>
/// <remarks>
/// <para>
/// The whole marshalled call deliberately contains no <c>ConfigureAwait(false)</c>: a posted callback runs with the
/// dispatcher installed as <see cref="SynchronizationContext.Current"/>, and the pre-body gates, the tool body and
/// the post-body reporting must all stay on the thread the components are bound to.
/// </para>
/// <para>
/// Descriptor drives every gate: permission category, source, tree-gate participation and budget bucket come from
/// <see cref="AgentToolDescriptor"/>, never from a name lookup.
/// </para>
/// </remarks>
internal sealed class TrackedAIFunction(
    AIFunction inner,
    ToolPipeline? tools,
    AgentPipeline? pipeline,
    AgentToolDescriptor descriptor) : DelegatingAIFunction(inner)
{
    private readonly ToolPipeline _tools = tools ?? new ToolPipeline();
    private readonly AgentToolDescriptor _descriptor = descriptor;
    private readonly AgentPipeline? _pipeline = pipeline;

    protected override async ValueTask<object?> InvokeCoreAsync(
        AIFunctionArguments arguments, CancellationToken cancellationToken)
    {
        var uiContext = _tools.ResolveContext();
        if (uiContext is not null && !ReferenceEquals(uiContext, SynchronizationContext.Current))
        {
            return await PipelineDispatch.RunOnContextAsync(uiContext, cancellationToken,
                () => InvokeCoreInnerAsync(arguments, cancellationToken));
        }
        return await InvokeCoreInnerAsync(arguments, cancellationToken);
    }

    private async ValueTask<object?> InvokeCoreInnerAsync(
        AIFunctionArguments arguments, CancellationToken cancellationToken)
    {
        var invocation = new ToolInvocation(_descriptor, arguments);

        if (_tools.SessionRouter is { } sessionRouter)
        {
            try
            {
                invocation = await sessionRouter.BeforeToolAsync(invocation, cancellationToken);
                ApplyArguments(arguments, invocation);
            }
            catch (Exception ex)
            {
                var error = new AgentToolError(
                    AgentToolErrorCodes.InterceptionFailed,
                    $"Tool '{Name}' interception failed: {ex.Message}");
                var message = Envelope(error);
                await sessionRouter.ReportToolResultAsync(
                    invocation, message, AgentToolOutcome.Failed, TimeSpan.Zero, ex, cancellationToken);
                await ReportAsync(message, AgentToolOutcome.Failed, TimeSpan.Zero, false, cancellationToken);
                return message;
            }
        }

        if (_tools.CheckRefusal(invocation) is { } refusal)
        {
            var message = Envelope(refusal);
            if (_tools.SessionRouter is { } refusalRouter)
                await refusalRouter.ReportToolResultAsync(
                    invocation, message, AgentToolOutcome.Refused, TimeSpan.Zero, null, cancellationToken);
            await ReportAsync(message, AgentToolOutcome.Refused, TimeSpan.Zero, false, cancellationToken);
            return message;
        }

        if (await _tools.CheckConfirmationAsync(invocation, cancellationToken) is { } denial)
        {
            var message = Envelope(denial);
            if (_tools.SessionRouter is { } denialRouter)
                await denialRouter.ReportToolResultAsync(
                    invocation, message, AgentToolOutcome.Refused, TimeSpan.Zero, null, cancellationToken);
            await ReportAsync(message, AgentToolOutcome.Refused, TimeSpan.Zero, false, cancellationToken);
            return message;
        }

        IDisposable? lease = null;
        try
        {
            lease = await EnterGateAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await ReportAsync(
                Envelope(new AgentToolError(AgentToolErrorCodes.Cancelled, "The tool call was cancelled before it started.")),
                AgentToolOutcome.Cancelled, TimeSpan.Zero, false, CancellationToken.None);
            throw;
        }
        catch (Exception ex)
        {
            var message = Envelope(new AgentToolError(
                AgentToolErrorCodes.Unexpected, $"Tool '{Name}' could not enter the tree gate: {ex.Message}"));
            if (_tools.SessionRouter is { } gateFailureRouter)
                await gateFailureRouter.ReportToolResultAsync(
                    invocation, message, AgentToolOutcome.Failed, TimeSpan.Zero, ex, cancellationToken);
            await ReportAsync(message, AgentToolOutcome.Failed, TimeSpan.Zero, false, CancellationToken.None);
            return message;
        }

        var elapsed = Stopwatch.StartNew();
        try
        {
            if (cancellationToken.IsCancellationRequested)
            {
                var cancelled = Envelope(
                    new AgentToolError(AgentToolErrorCodes.Cancelled, "The tool call was cancelled before it started."));
                if (_tools.SessionRouter is { } cancelRouter)
                    await cancelRouter.ReportToolResultAsync(
                        invocation, cancelled, AgentToolOutcome.Cancelled, TimeSpan.Zero, null, cancellationToken);
                await ReportAsync(cancelled, AgentToolOutcome.Cancelled, TimeSpan.Zero, false, CancellationToken.None);
                throw new OperationCanceledException(cancellationToken);
            }

            if (_pipeline is not null)
                await _pipeline.PublishAsync(new AgentToolCallStarted(Name), cancellationToken);

            object? result;
            try
            {
                try
                {
                    result = await base.InvokeCoreAsync(arguments, cancellationToken);
                }
                finally
                {
                    _tools.NotifyAfterExecution();
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                elapsed.Stop();
                var cancelled = Envelope(
                    new AgentToolError(AgentToolErrorCodes.Cancelled, $"Tool '{Name}' was cancelled."));
                if (_tools.SessionRouter is { } bodyCancelRouter)
                    await bodyCancelRouter.ReportToolResultAsync(
                        invocation, cancelled, AgentToolOutcome.Cancelled, elapsed.Elapsed, null, cancellationToken);
                await ReportAsync(cancelled, AgentToolOutcome.Cancelled, elapsed.Elapsed, true, CancellationToken.None);
                throw;
            }
            catch (AgentToolException ex)
            {
                elapsed.Stop();
                var message = Envelope(ex.Error);
                if (_tools.SessionRouter is { } expectedFailureRouter)
                    await expectedFailureRouter.ReportToolResultAsync(
                        invocation, message, AgentToolOutcome.Failed, elapsed.Elapsed, ex, cancellationToken);
                await ReportAsync(message, AgentToolOutcome.Failed, elapsed.Elapsed, true, cancellationToken);
                return message;
            }
            catch (Exception ex)
            {
                elapsed.Stop();
                var message = Envelope(new AgentToolError(
                    AgentToolErrorCodes.Unexpected, $"Tool '{Name}' threw an unhandled exception: {ex.Message}"));
                if (_tools.SessionRouter is { } failureRouter)
                    await failureRouter.ReportToolResultAsync(
                        invocation, message, AgentToolOutcome.Failed, elapsed.Elapsed, ex, cancellationToken);
                await ReportAsync(message, AgentToolOutcome.Failed, elapsed.Elapsed, true, cancellationToken);
                return message;
            }

            result = CapResult(result);
            elapsed.Stop();
            if (_tools.SessionRouter is { } successRouter)
                result = await successRouter.AfterToolAsync(
                    invocation, result, AgentToolOutcome.Succeeded, elapsed.Elapsed, null, cancellationToken, executed: true);
            await ReportAsync(result?.ToString() ?? string.Empty, AgentToolOutcome.Succeeded, elapsed.Elapsed, true, cancellationToken);
            return result;
        }
        finally
        {
            lease?.Dispose();
        }
    }

    private async ValueTask<IDisposable?> EnterGateAsync(CancellationToken cancellationToken)
    {
        if (!_descriptor.TakesTreeGate) return null;

        if (_tools.ToolGate?.Invoke() is { } treeGate)
            return await treeGate.EnterAsync(Access, cancellationToken);

        if (_tools.MutationGate?.Invoke() is { } legacyGate)
        {
            await legacyGate.WaitAsync(cancellationToken);
            return new SemaphoreLease(legacyGate);
        }

        return null;
    }

    // 拦截器可以换参数字典；必须写回 wrapper 实际交给 function 的那一份。
    private static void ApplyArguments(AIFunctionArguments arguments, ToolInvocation invocation)
    {
        if (ReferenceEquals(arguments, invocation.Arguments)) return;

        arguments.Clear();
        foreach (var pair in invocation.Arguments)
            arguments[pair.Key] = pair.Value;
    }

    private ToolAccess Access
        => (_descriptor.RequiredPermissions & ~(AgentPermissions.Observe | AgentPermissions.Interact)) == 0
            ? ToolAccess.Shared
            : ToolAccess.Exclusive;

    /// <summary>
    /// Replaces an over-large text result with a short envelope.
    /// </summary>
    private object? CapResult(object? result)
    {
        var limit = _tools.MaxResultChars?.Invoke();
        if (limit is not int cap || cap <= 0) return result;

        var length = result switch
        {
            string text => text.Length,
            JsonElement element => element.GetRawText().Length,
            _ => -1,
        };
        if (length < 0 || length <= cap) return result;

        return new VeloxJsonObject
        {
            ["status"] = "truncated",
            ["message"] = $"The tool result was {length} characters, over the {cap}-character limit. "
                        + "Narrow the query (filters, smaller ranges, or a summary tool) and retry.",
            ["originalLength"] = length,
            ["limit"] = cap,
        }.ToJson();
    }

    private ValueTask ReportAsync(
        string result, AgentToolOutcome outcome, TimeSpan elapsed, bool executed, CancellationToken cancellationToken)
        => _pipeline is null
            ? default
            : _pipeline.PublishAsync(new AgentToolCallCompleted(Name, result, outcome, elapsed, executed), cancellationToken);

    private static string Envelope(AgentToolError error)
    {
        var obj = new VeloxJsonObject
        {
            ["status"] = "error",
            ["code"] = error.Code,
            ["message"] = error.Message,
        };
        if (error.Details is { Count: > 0 } details)
        {
            var detailObject = new VeloxJsonObject();
            foreach (var pair in details)
                detailObject[pair.Key] = ToJsonValue(pair.Value);
            obj["details"] = detailObject;
        }
        return obj.ToJson();
    }

    private static VeloxJsonValue ToJsonValue(object? value)
    {
        if (value is null) return VeloxJsonValue.Null;
        if (value is VeloxJsonValue json) return json;
        try { return VeloxJsonValue.From(value); }
        catch { return value.ToString() ?? string.Empty; }
    }

}
