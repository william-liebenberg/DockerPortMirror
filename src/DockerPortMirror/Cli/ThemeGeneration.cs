using System.Runtime.InteropServices;

namespace DockerPortMirror.Cli;

/// <summary>Publishes a starter theme without replacing an existing destination.</summary>
internal static partial class ThemeGeneration
{
    public static Task<int> RunAsync(string path, TextWriter error, Action<Stream> writeTheme) =>
        RunAsync(path, error, writeTheme, TryPublishAtomically);

    internal static async Task<int> RunAsync(string path, TextWriter error, Action<Stream> writeTheme, Func<string, string, bool> tryPublishAtomically)
    {
        try
        {
            path = Path.GetFullPath(path);
            Publish(path, writeTheme, tryPublishAtomically);
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await error.WriteLineAsync($"ERROR: Could not generate dashboard theme '{path}'. {ex.Message}");
            return 1;
        }
    }

    private static void Publish(string path, Action<Stream> writeTheme, Func<string, string, bool> tryPublishAtomically)
    {
        // Stage in the destination directory so atomic publication stays on the same filesystem.
        var temporaryPath = Path.Combine(Path.GetDirectoryName(path)!, $".theme-{Guid.NewGuid():N}.tmp");
        WriteNewFile(temporaryPath, writeTheme);
        try
        {
            if (tryPublishAtomically(temporaryPath, path))
                return;

            // Some Unix filesystems do not support hard links. Copy the staged contents into an
            // exclusively created destination instead. A racing generator cannot replace it.
            using var stagedTheme = File.OpenRead(temporaryPath);
            WriteNewFile(path, stagedTheme.CopyTo);
        }
        finally
        {
            DeleteBestEffort(temporaryPath);
        }
    }

    private static void WriteNewFile(string path, Action<Stream> write)
    {
        var created = false;
        var complete = false;
        try
        {
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                write(stream);
            }
            complete = true;
        }
        catch (ArgumentOutOfRangeException ex) when (ex.ParamName == "value" && created)
        {
            // FileStream can report a filesystem file-size limit (EFBIG) this way.
            throw new IOException("File too large for the filesystem or process limit.", ex);
        }
        finally
        {
            if (created && !complete)
                DeleteBestEffort(path);
        }
    }

    private static void DeleteBestEffort(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Preserve the original failure if cleanup also fails.
        }
    }

    private static bool TryPublishAtomically(string temporaryPath, string path)
    {
        if (OperatingSystem.IsWindows())
        {
            File.Move(temporaryPath, path, overwrite: false);
            return true;
        }

        // Unix File.Move can check for existence and then rename, which races another publisher.
        // Link creates the destination atomically only if it does not exist.
        return Link(temporaryPath, path) == 0;
    }

    [LibraryImport("libc", EntryPoint = "link", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Link(string existingPath, string newPath);
}
