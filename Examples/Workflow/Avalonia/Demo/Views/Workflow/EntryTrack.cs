using VeloxDev.AI.Pipelines;

namespace Demo;

/// <summary>Tracks incremental emission of one transcript entry into the markdown view.</summary>
internal sealed class EntryTrack(AgentTranscriptEntry entry, string id)
{
    /// <summary>The entry being streamed.</summary>
    public AgentTranscriptEntry Entry { get; } = entry;

    /// <summary>The transcript key of the entry.</summary>
    public string Id { get; } = id;

    /// <summary>The step currently open for this entry, if any.</summary>
    public string? StepId { get; set; }

    /// <summary>How much of the entry's text has been emitted.</summary>
    public int Emitted { get; set; }

    /// <summary>Whether the entry has been closed.</summary>
    public bool Closed { get; set; }
}
