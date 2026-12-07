using System.Text;

namespace VeloxDev.Cli.Tasks;

/// <summary>Writes small files through a same-directory temporary file and an atomic replace.</summary>
/// <remarks>
/// A temp file on the same volume is what makes the final move atomic. Metadata readers therefore see either
/// the previous complete document or the next complete document, never a half-written one.
/// </remarks>
public static class AtomicFile
{
    /// <summary>UTF-8 without a byte-order mark.</summary>
    public static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>Replaces <paramref name="path"/> with <paramref name="contents"/>.</summary>
    public static void WriteAllText(string path, string contents)
        => WriteAllBytes(path, Utf8NoBom.GetBytes(contents));

    /// <summary>Replaces <paramref name="path"/> with <paramref name="contents"/>.</summary>
    public static void WriteAllBytes(string path, ReadOnlySpan<byte> contents)
    {
        var directory = Path.GetDirectoryName(path)
            ?? throw new TaskStoreException($"'{path}' has no directory.");
        Directory.CreateDirectory(directory);

        var temp = Path.Combine(directory, $".veloxdev-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(
                temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                stream.Write(contents);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            try { File.Delete(temp); } catch { /* best effort */ }
            throw;
        }
    }

    /// <summary>Reads a text file, refusing anything larger than <paramref name="maxBytes"/>.</summary>
    public static string ReadAllText(string path, int maxBytes)
    {
        var length = new FileInfo(path).Length;
        if (length > maxBytes)
            throw new TaskStoreException($"'{path}' is larger than the {maxBytes}-byte limit.");
        return File.ReadAllText(path, Utf8NoBom);
    }
}
