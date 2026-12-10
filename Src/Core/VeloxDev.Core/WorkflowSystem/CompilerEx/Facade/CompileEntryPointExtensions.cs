namespace VeloxDev.WorkflowSystem;

/// <summary>Controls the compile-entry state of an <see cref="ICompileEntryPoint"/>.</summary>
/// <remarks>
/// The state is explicit and defaults to closed. A parent change moves the state to the new tree without changing
/// it; call <see cref="CloseEntryPoint"/> when the component should stop participating in compilation there.
/// </remarks>
public static class CompileEntryPointExtensions
{
    /// <summary>Marks the entry open for its current tree.</summary>
    /// <param name="entry">The entry to open.</param>
    public static void OpenEntryPoint(this ICompileEntryPoint entry)
        => CompileEntryPointRegistry.SetOpen(entry, true);

    /// <summary>Marks the entry closed for its current tree.</summary>
    /// <param name="entry">The entry to close.</param>
    public static void CloseEntryPoint(this ICompileEntryPoint entry)
        => CompileEntryPointRegistry.SetOpen(entry, false);
}
