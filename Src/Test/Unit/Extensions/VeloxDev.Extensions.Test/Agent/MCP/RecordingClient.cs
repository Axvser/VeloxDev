using VeloxDev.AI.Safety;
using Microsoft.Extensions.AI;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Text.Json;
using System.Threading.Tasks;
using VeloxDev.AI;
using VeloxDev.AI.MCP;

using VeloxDev.Extensions.Test.Agent;


namespace VeloxDev.Extensions.Test.Agent.MCP;

internal sealed class RecordingClient : IAsyncDisposable
{
    private int _disposals;

    internal int Disposals => Volatile.Read(ref _disposals);

    public ValueTask DisposeAsync()
    {
        Interlocked.Increment(ref _disposals);
        return ValueTask.CompletedTask;
    }
}
