using System.ComponentModel;
using System.Runtime.InteropServices;

namespace DockerPortMirror.Cli;

/// <summary>Publishes a complete starter theme without replacing an existing destination.</summary>
internal static partial class ThemeGeneration
{
    public static async Task<int> RunAsync(string path, TextWriter error, Action<Stream> writeTheme)
    {
        try
        {
            path = Path.GetFullPath(path);
            Publish(path, writeTheme);
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await error.WriteLineAsync($"ERROR: Could not generate dashboard theme '{path}'. {ex.Message}");
            return 1;
        }
    }

    private static void Publish(string path, Action<Stream> writeTheme)
    {
        // Stage in the destination directory so publication stays on the same filesystem.
        var temporaryPath = Path.Combine(Path.GetDirectoryName(path)!, $".theme-{Guid.NewGuid():N}.tmp");
        var ownsTemporaryFile = false;
        try
        {
            try
            {
                using var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                ownsTemporaryFile = true;
                writeTheme(stream);
            }
            catch (ArgumentOutOfRangeException ex) when (ex.ParamName == "value" && ownsTemporaryFile)
            {
                // FileStream can report a filesystem file-size limit (EFBIG) this way.
                throw new IOException("File too large for the filesystem or process limit.", ex);
            }

            if (OperatingSystem.IsWindows())
            {
                File.Move(temporaryPath, path, overwrite: false);
                ownsTemporaryFile = false;
            }
            else
            {
                // Unix File.Move can check for existence and then rename, which races another publisher.
                // Link creates the destination atomically only if it does not exist.
                if (Link(temporaryPath, path) != 0)
                {
                    var cause = new Win32Exception(Marshal.GetLastPInvokeError());
                    throw new IOException(cause.Message, cause);
                }
            }
        }
        finally
        {
            if (ownsTemporaryFile)
            {
                try
                {
                    File.Delete(temporaryPath);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Cleanup is best effort; preserve the original failure for the user.
                }
            }
        }
    }

    [LibraryImport("libc", EntryPoint = "link", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Link(string existingPath, string newPath);
}
