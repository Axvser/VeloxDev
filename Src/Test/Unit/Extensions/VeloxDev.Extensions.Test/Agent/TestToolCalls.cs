using System;
using System.Collections.Generic;
using VeloxDev.AI;
using VeloxDev.Serialization;

namespace VeloxDev.Extensions.Test.Agent;

internal static class TestToolCalls
{
    public static string Envelope(AgentToolException exception)
    {
        var error = exception.Error;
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
                detailObject[pair.Key] = ToJson(pair.Value);
            obj["details"] = detailObject;
        }
        return obj.ToJson();
    }

    private static VeloxJsonValue ToJson(object? value)
    {
        if (value is null) return VeloxJsonValue.Null;
        if (value is VeloxJsonValue json) return json;
        try { return VeloxJsonValue.From(value); }
        catch { return value.ToString() ?? string.Empty; }
    }
}
