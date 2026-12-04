using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.Serialization;
using VeloxDev.Core.WorkflowSystem.CompilerEx;

namespace VeloxDev.Serialization;

/// <summary>
/// Persists an <see cref="ExecutionCheckpoint"/>: the JSON form, and the <see cref="IExecutionCheckpointStore"/>
/// that keeps it in a file.
/// </summary>
/// <remarks>
/// <para>
/// <b>It goes through the same settings the rest of the library uses</b> — the ones behind
/// <see cref="ViewModelSerializer"/> — rather than a private set of its own, so a checkpoint and the graph it
/// belongs to are written the same way, and a payload keeps its shape: a dictionary comes back as a dictionary
/// rather than a loosely typed tree.
/// </para>
/// <para>
/// <b>Numbers do not keep their type, and that is measured, not assumed.</b> A payload is
/// <see cref="object"/>, and JSON has one integer type: an <see cref="int"/> that went in comes back as a
/// <see cref="long"/>, a <see cref="float"/> as a <see cref="double"/>. No setting helps — the archive format
/// writes an enum as its underlying integer and a primitive as a bare JSON value by design. The engine's own fields
/// (<see cref="ExecutionCheckpoint.Attempt"/>, the keys, the shape) are exact; a node that pattern-matches a
/// payload on <see cref="int"/> will not match after a resume. The store that keeps the object graph as it is —
/// <see cref="InMemoryCheckpointStore"/> — has no such gap.
/// </para>
/// <para>
/// <b>A checkpoint is a plain document, not a view model</b>, which is why it does not go through
/// <see cref="ViewModelSerializer.Serialize{T}(T)"/>: that surface is constrained to
/// <see cref="System.ComponentModel.INotifyPropertyChanged"/>. It takes part in the archive format by declaring
/// itself serializable — see <see cref="ArchivableAttribute"/>.
/// </para>
/// <para>
/// Like <see cref="CompiledGraphEx"/>, this stays in this assembly while the engine and the general view-model
/// surface live in <c>VeloxDev.Core</c>: these two are the workflow domain's own wrappers over it.
/// </para>
/// </remarks>
/// <seealso cref="FileCheckpointStore"/>
public static class CheckpointEx
{
    /// <summary>Writes a checkpoint as JSON.</summary>
    /// <param name="checkpoint">The checkpoint to write.</param>
    /// <returns>The JSON text, indented — it is a file a person may end up opening.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="checkpoint"/> is <c>null</c>.</exception>
    public static string SerializeCheckpoint(this ExecutionCheckpoint checkpoint)
    {
        if (checkpoint is null) throw new ArgumentNullException(nameof(checkpoint));
        return VeloxJsonSerializer.Serialize(checkpoint, indented: true);
    }

    /// <summary>Reads a checkpoint back.</summary>
    /// <param name="json">What <see cref="SerializeCheckpoint"/> wrote.</param>
    /// <returns>The checkpoint, or <c>null</c> when the text is empty or is not a checkpoint.</returns>
    public static ExecutionCheckpoint? DeserializeCheckpoint(this string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;

        try
        {
            var checkpoint = VeloxJsonSerializer.Deserialize<ExecutionCheckpoint>(json);
            if (checkpoint is null) return null;

            EnsureSupported(checkpoint, "the checkpoint text");
            checkpoint.FormatVersion = ExecutionCheckpoint.CurrentFormatVersion;
            return checkpoint;
        }
        catch (InvalidDataException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    // 版本比本编译新就无法安全解释：字段可能已被重新解释。缺失（0）是版本化之前的文档，按当前格式读入。
    internal static void EnsureSupported(ExecutionCheckpoint checkpoint, string source)
    {
        if (checkpoint.FormatVersion < 0 || checkpoint.FormatVersion > ExecutionCheckpoint.CurrentFormatVersion)
        {
            throw new InvalidDataException(
                $"{source} uses checkpoint format {checkpoint.FormatVersion}; " +
                $"this build reads format {ExecutionCheckpoint.CurrentFormatVersion} and older.");
        }
    }
}

/// <summary>
/// A checkpoint store backed by one file, so a run's place outlives the process that took it.
/// </summary>
/// <remarks>
/// <para>
/// <b>One store, one file, one run.</b> Each save replaces the file's contents; the directory is created on the
/// first save if it does not exist.
/// </para>
/// <para>
/// The engine can have two fan-out branches saving at once (they interleave rather than run on separate threads,
/// but an await is enough to overlap them), so writes are serialised behind a gate — two writers on one file would
/// otherwise be free to interleave their bytes.
/// </para>
/// <para>
/// A save writes a temporary file, flushes it to disk and replaces the target. A crash or a concurrent reader
/// therefore observes the previous complete document or the new one, never a half-written file. Two store
/// instances over the same path (the shape of two processes) are not gated against each other; the last complete
/// save wins whole.
/// </para>
/// </remarks>
public sealed class FileCheckpointStore : IExecutionCheckpointStore
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Creates the store.</summary>
    /// <param name="path">The file to keep the checkpoint in. Created, with its directory, on the first save.</param>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is <c>null</c> or empty.</exception>
    public FileCheckpointStore(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentNullException(nameof(path));
        Path = path;
    }

    /// <summary>The file this store reads and writes.</summary>
    public string Path { get; }

    /// <inheritdoc />
    public async Task SaveAsync(ExecutionCheckpoint checkpoint, CancellationToken cancellationToken)
    {
        // 序列化放在门外：门下只留 I/O，别的分支不必等它的 CPU。
        var json = checkpoint.SerializeCheckpoint();

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await WriteAtomicallyAsync(json, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    /// <exception cref="InvalidDataException">
    /// The file exists and is not empty, but its contents are not a checkpoint. A missing or empty file still
    /// returns <see langword="null"/> — that is "nothing was saved", not corruption.
    /// </exception>
    public async Task<ExecutionCheckpoint?> LoadAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var json = await ReadAllTextWhenPresentAsync(cancellationToken).ConfigureAwait(false);
            if (json is null) return null;
            if (string.IsNullOrWhiteSpace(json)) return null;

            try
            {
                var checkpoint = VeloxJsonSerializer.Deserialize<ExecutionCheckpoint>(json)
                    ?? throw new InvalidDataException($"The checkpoint file '{Path}' contains JSON null.");

                CheckpointEx.EnsureSupported(checkpoint, $"The checkpoint file '{Path}'");
                checkpoint.FormatVersion = ExecutionCheckpoint.CurrentFormatVersion;
                return checkpoint;
            }
            catch (InvalidDataException)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (IOException)
            {
                throw;
            }
            catch (UnauthorizedAccessException)
            {
                throw;
            }
            catch (Exception exception)
            {
                throw new InvalidDataException(
                    $"The checkpoint file '{Path}' is not a readable checkpoint.", exception);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    // 先写同目录临时文件并刷盘，再替换目标：崩溃或并发读只会看到旧版或新版，不会看到半份 JSON。
    private async Task WriteAtomicallyAsync(string json, CancellationToken cancellationToken)
    {
        var directory = System.IO.Path.GetDirectoryName(Path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        var temp = Path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(json);
#if NET8_0_OR_GREATER
            await using (var stream = new FileStream(
                             temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, useAsync: true))
            {
                await stream.WriteAsync(bytes, 0, bytes.Length, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }
#else
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(flushToDisk: true);
            }
#endif
            Publish(temp);
        }
        finally
        {
            TryDelete(temp);
        }
    }

    // 替换的瞬间目录项可能短暂不可见；对「文件曾经存在」的调用方重试几次，把平台窗口挡在存储内部。
    private async Task<string?> ReadAllTextWhenPresentAsync(CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                if (!File.Exists(Path))
                {
                    if (attempt < 4)
                    {
                        await Task.Delay(5, cancellationToken).ConfigureAwait(false);
                        continue;
                    }

                    return null;
                }

                return await ReadAllTextSharedAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (FileNotFoundException) when (attempt < 4)
            {
                await Task.Delay(5, cancellationToken).ConfigureAwait(false);
            }
            catch (DirectoryNotFoundException) when (attempt < 4)
            {
                await Task.Delay(5, cancellationToken).ConfigureAwait(false);
            }
            catch (IOException) when (attempt < 4)
            {
                // Windows 在替换目标时可能短暂要求独占；重试比把一次正常的替换报成损坏更接近真实语义。
                await Task.Delay(5, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    // 读者带 FileShare.Delete，Windows 上的替换才不会与正在读的句柄互相阻塞。
    private async Task<string> ReadAllTextSharedAsync(CancellationToken cancellationToken)
    {
#if NET8_0_OR_GREATER
        await using var stream = new FileStream(
            Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, useAsync: true);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
#else
        using var stream = new FileStream(
            Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
#endif
    }

    private void Publish(string temp)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                if (File.Exists(Path))
                {
                    File.Replace(temp, Path, destinationBackupFileName: null);
                }
                else
                {
                    File.Move(temp, Path);
                }

                return;
            }
            catch (IOException) when (attempt < 3)
            {
                // 杀毒软件或另一个打开句柄可能短暂挡住替换；重试比把半份文件留给读者好。
                Thread.Sleep(10);
            }
            catch (FileNotFoundException)
            {
                File.Move(temp, Path);
                return;
            }
            catch (PlatformNotSupportedException)
            {
                // 某些平台不实现 File.Replace；退化为删除后移动，至少保证最终只留完整文件。
                if (File.Exists(Path)) File.Delete(Path);
                File.Move(temp, Path);
                return;
            }
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
