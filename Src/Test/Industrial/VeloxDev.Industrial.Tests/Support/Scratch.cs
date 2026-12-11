using VeloxDev.Testing;

namespace VeloxDev.Industrial.Tests.Support;

/// <summary>
/// A writable scratch directory for file-backed tests inside the test output directory.
/// </summary>
/// <remarks>
/// The OS temp directory is denied to test hosts in some sandboxes; the test output directory is writable.
/// </remarks>
internal static class Scratch
{
    /// <summary>Creates a new scratch directory and returns its absolute path.</summary>
    internal static string Create() => TestPaths.CreateDirectory("veloxdev-industrial");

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
