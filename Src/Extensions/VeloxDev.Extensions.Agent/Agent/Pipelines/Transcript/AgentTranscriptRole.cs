using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using VeloxDev.MVVM;
using VeloxDev.Serialization;

namespace VeloxDev.AI.Pipelines;

/// <summary>What an entry in the conversation is.</summary>
public enum AgentTranscriptRole
{
    /// <summary>Something the user said.</summary>
    User,

    /// <summary>The answer, as the user reads it.</summary>
    Assistant,

    /// <summary>The model's thinking, shown separately from the answer.</summary>
    Reasoning,

    /// <summary>A tool the agent used.</summary>
    ToolCall,

    /// <summary>The run failed.</summary>
    Error,
}
