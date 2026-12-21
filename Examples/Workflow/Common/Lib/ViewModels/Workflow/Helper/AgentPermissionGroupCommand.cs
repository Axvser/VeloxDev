using System;
using System.Windows.Input;
using VeloxDev.AI.Safety;

namespace Demo.ViewModels.Workflow.Helper;

/// <summary>Toggles one permission group bit and writes the recomposed grant back to the session.</summary>
public sealed class AgentPermissionGroupCommand : ICommand
{
    private readonly AgentPermissions _group;
    private readonly Func<AgentPermissions> _current;
    private readonly Action<AgentPermissions> _apply;

    public AgentPermissionGroupCommand(
        AgentPermissions group, Func<AgentPermissions> current, Action<AgentPermissions> apply)
    {
        _group = group;
        _current = current;
        _apply = apply;
    }

    public event EventHandler? CanExecuteChanged { add { } remove { } }

    public bool CanExecute(object? parameter) => true;

    public void Execute(object? parameter)
    {
        var granted = _current();
        if ((granted & _group) == 0) granted |= _group;
        else granted &= ~_group;
        _apply(granted);
    }
}
