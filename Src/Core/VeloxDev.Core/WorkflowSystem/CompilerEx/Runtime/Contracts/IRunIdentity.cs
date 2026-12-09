using System.Collections.ObjectModel;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;


/// <summary>Stable identity of one run session.</summary>
public interface IRunIdentity
{
    /// <summary>Unique identifier of this run session.</summary>
    Guid Uid { get; set; }

    /// <summary>The run this session belongs to, or <see langword="null"/> before the engine assigns one.</summary>
    string? RunId { get; set; }

    /// <summary>Next execution sequence number (auto-incremented where the implementation supports it).</summary>
    int Sequence { get; set; }
}
