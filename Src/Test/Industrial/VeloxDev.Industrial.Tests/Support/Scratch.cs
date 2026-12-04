namespace VeloxDev.Industrial.Tests.Support;

/// <summary>
/// A writable scratch directory for file-backed tests, chosen at runtime.
/// </summary>
/// <remarks>
/// The OS temp directory is the normal choice. Some sandboxes deny it to test hosts while still allowing the
/// test output directory, so the fallback keeps the durability tests runnable there too.
/// </remarks>
internal static class Scratch
{
    /// <summary>Creates a new scratch directory and returns its absolute path.</summary>
    public static string Create()
    {
        var candidates = new[]
        {
            Path.Combine(Path.GetTempPath(), "veloxdev-industrial", Guid.NewGuid().ToString("N")),
            Path.Combine(AppContext.BaseDirectory, "scratch", Guid.NewGuid().ToString("N")),
        };

        Exception? last = null;
        foreach (var candidate in candidates)
        {
            try
            {
                Directory.CreateDirectory(candidate);
                return candidate;
            }
            catch (Exception exception) when (exception is UnauthorizedAccessException or IOException)
            {
                last = exception;
            }
        }

        throw new IOException("no writable scratch directory was available", last);
    }

    /// <summary>Deletes a scratch directory, ignoring a lock that outlives the test.</summary>
    /// <param name="directory">The path returned by <see cref="Create"/>.</param>
    public static void Delete(string directory)
    {
        try
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
