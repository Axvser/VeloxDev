using Microsoft.Extensions.AI;

namespace VeloxDev.Cli;

/// <summary>
/// A tool whose schema comes from the session and whose call is routed through the host's policy, audit and
/// current-session resolution.
/// </summary>
internal sealed class SessionBoundAIFunction : DelegatingAIFunction
{
    private readonly WorkflowSessionHost _host;
    private readonly string _name;
    private readonly bool _readOnly;

    public SessionBoundAIFunction(WorkflowSessionHost host, AIFunction template, bool readOnly)
        : base(template)
    {
        _host = host;
        _name = template.Name;
        _readOnly = readOnly;
    }

    protected override ValueTask<object?> InvokeCoreAsync(
        AIFunctionArguments arguments, CancellationToken cancellationToken)
        => _host.InvokeToolAsync(_name, arguments, _readOnly, cancellationToken);
}
