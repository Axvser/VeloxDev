using System;
using System.Collections.Generic;
using System.Globalization;
using VeloxDev.Serialization;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.AI.Workflow;

internal static class WorkflowValueHash
{
    // 描述符里指向分块读取工具的名字；工具改名时这里跟着改。
    internal const string ReadWithTool = "ReadComponentProperty";

    // FNV-1a 64：进程间稳定，大值只比指纹，不去逐字符比较整段文本。
    internal static string Of(string text)
    {
        const ulong offset = 14695981039346656037UL;
        const ulong prime = 1099511628211UL;

        var hash = offset;
        foreach (var character in text)
        {
            hash ^= character;
            hash *= prime;
        }

        return hash.ToString("x16", CultureInfo.InvariantCulture);
    }
}
