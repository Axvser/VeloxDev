using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.AI.Workflow;

// 宿主目录内的文本产物写入口：路径锁在目录里，先写临时文件再原子替换。
internal sealed class DirectoryAgentArtifactSink : IAgentArtifactSink
{
    internal DirectoryAgentArtifactSink(string directory)
        => Root = WorkflowFileSandbox.NormalizeRoot(directory);

    internal string Root { get; }

    public Task<string> WriteAsync(
        string relativePath,
        string content,
        bool overwrite,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var full = WorkflowFileSandbox.Resolve(Root, relativePath);
            if (File.Exists(full) && !overwrite)
                throw new IOException($"Artifact '{relativePath}' already exists. Pass overwrite=true to replace it.");

            var directory = Path.GetDirectoryName(full);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

            var temp = WorkflowFileSandbox.ResolveWithinRoot(Root, full + ".tmp");
            try
            {
                File.WriteAllText(temp, content ?? string.Empty, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                if (File.Exists(full)) File.Delete(full);
                File.Move(temp, full);
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }

            return full;
        }, cancellationToken);
    }
}
