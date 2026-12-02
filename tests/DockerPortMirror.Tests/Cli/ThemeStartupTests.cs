using System.Diagnostics;
using DockerPortMirror.Cli;
using DockerPortMirror.Dashboard;

namespace DockerPortMirror.Tests.Cli;

public sealed class ThemeStartupTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Generate_theme_writes_the_default_and_exits_without_mirroring(bool withConfig)
    {
        var directory = CreateTempDirectory();
        try
        {
            var args = new List<string> { "--generate-theme" };
            if (withConfig)
            {
                File.WriteAllText(Path.Combine(directory.FullName, "config.json"), "not JSON");
                args.AddRange(["--config", "config.json", "--context", "unused", "--no-dashboard"]);
            }

            var (exitCode, output, error) = await RunAsync(directory, [.. args]);

            Assert.Equal(0, exitCode);
            Assert.Empty(output);
            Assert.Empty(error);
            var path = Path.Combine(directory.FullName, "theme.json");
            Assert.Equal(withConfig ? 2 : 1, Directory.GetFileSystemEntries(directory.FullName).Length);
            Assert.Equal(DashboardTheme.Default, DashboardTheme.Load(new FileInfo(path)));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Generate_theme_does_not_replace_an_existing_destination(bool isDirectory)
    {
        var directory = CreateTempDirectory();
        try
        {
            var path = Path.Combine(directory.FullName, "theme.json");
            const string existingTheme = """{"Background":"#123456"}""";
            if (isDirectory)
                Directory.CreateDirectory(path);
            else
                File.WriteAllText(path, existingTheme);

            var (exitCode, output, error) = await RunAsync(directory, "--generate-theme");

            Assert.Equal(1, exitCode);
            Assert.Empty(output);
            var prefix = $"ERROR: Could not generate dashboard theme '{path}'. ";
            Assert.StartsWith(prefix, error, StringComparison.Ordinal);
            Assert.NotEmpty(error[prefix.Length..].Trim());
            Assert.Equal(path, Assert.Single(Directory.EnumerateFileSystemEntries(directory.FullName)));
            if (isDirectory)
                Assert.Empty(Directory.EnumerateFileSystemEntries(path));
            else
                Assert.Equal(existingTheme, File.ReadAllText(path));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Generate_theme_rolls_back_a_partial_write_and_allows_retry()
    {
        var directory = CreateTempDirectory();
        try
        {
            var path = Path.Combine(directory.FullName, "theme.json");
            using var error = new StringWriter();
            const string cause = "Simulated write failure after creating the staging file.";

            var exitCode = await ThemeGeneration.RunAsync(path, error, stream =>
            {
                stream.Write("{\"Background\":"u8);
                stream.Flush();
                var stagingFile = Assert.Single(Directory.EnumerateFiles(directory.FullName));
                Assert.NotEqual(path, stagingFile);
                throw new IOException(cause);
            });

            Assert.Equal(1, exitCode);
            Assert.Equal($"ERROR: Could not generate dashboard theme '{path}'. {cause}{Environment.NewLine}", error.ToString());
            Assert.Empty(Directory.EnumerateFileSystemEntries(directory.FullName));

            var (retryExitCode, _, retryError) = await RunAsync(directory, "--generate-theme");
            Assert.Equal(0, retryExitCode);
            Assert.Empty(retryError);
            Assert.Equal(path, Assert.Single(Directory.EnumerateFileSystemEntries(directory.FullName)));
            Assert.Equal(DashboardTheme.Default, DashboardTheme.Load(new FileInfo(path)));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Generate_theme_reports_a_subprocess_write_failure_without_publishing()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This test uses a Linux file-size limit.");
        var directory = CreateTempDirectory();
        try
        {
            var path = Path.Combine(directory.FullName, "theme.json");
            var (exitCode, output, error) = await RunAsync(directory, limitFileSize: true, "--generate-theme");

            Assert.True(exitCode == 1, $"Expected exit code 1, got {exitCode}. stderr: {error}");
            Assert.Empty(output);
            Assert.StartsWith($"ERROR: Could not generate dashboard theme '{path}'. ", error, StringComparison.Ordinal);
            Assert.Contains("File too large", error, StringComparison.OrdinalIgnoreCase);
            Assert.Empty(Directory.EnumerateFileSystemEntries(directory.FullName));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Concurrent_generators_publish_only_one_complete_theme()
    {
        var directory = CreateTempDirectory();
        try
        {
            var path = Path.Combine(directory.FullName, "theme.json");
            var results = await Task.WhenAll(RunAsync(directory, "--generate-theme"), RunAsync(directory, "--generate-theme"));

            Assert.Empty(Assert.Single(results, result => result.ExitCode == 0).Error);
            Assert.Contains(path, Assert.Single(results, result => result.ExitCode == 1).Error, StringComparison.Ordinal);
            Assert.Equal(path, Assert.Single(Directory.EnumerateFileSystemEntries(directory.FullName)));
            Assert.Equal(DashboardTheme.Default, DashboardTheme.Load(new FileInfo(path)));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Conflicting_theme_options_do_not_generate_a_file()
    {
        var directory = CreateTempDirectory();
        try
        {
            File.WriteAllText(Path.Combine(directory.FullName, "custom.json"), "{}");

            var (exitCode, _, error) = await RunAsync(directory, "--generate-theme", "--theme", "custom.json");

            Assert.NotEqual(0, exitCode);
            Assert.Contains("--generate-theme cannot be combined with --theme", error, StringComparison.Ordinal);
            Assert.False(File.Exists(Path.Combine(directory.FullName, "theme.json")));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(false, "{", "Malformed JSON")]
    [InlineData(true, """{"Title":"red"}""", "Property 'Title'")]
    [InlineData(false, """{"Title":"\uD800"}""", "Property 'Title' contains invalid Unicode")]
    [InlineData(true, """{"\uDC00":"#123456"}""", "A property name contains invalid Unicode")]
    public async Task Invalid_theme_is_reported_before_configuration_or_mirroring(bool noDashboard, string json, string message)
    {
        var directory = CreateTempDirectory();
        try
        {
            var theme = Path.Combine(directory.FullName, "theme.json");
            var config = Path.Combine(directory.FullName, "config.json");
            File.WriteAllText(theme, json);
            File.WriteAllText(config, "not JSON");

            var args = new List<string> { "--theme", "theme.json", "--config", "config.json" };
            if (noDashboard)
                args.Add("--no-dashboard");

            var (exitCode, output, error) = await RunAsync(directory, [.. args]);

            Assert.Equal(1, exitCode);
            Assert.Empty(output);
            Assert.Contains("Invalid dashboard theme", error, StringComparison.Ordinal);
            Assert.Contains(theme, error, StringComparison.Ordinal);
            Assert.Contains(message, error, StringComparison.Ordinal);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void Test_directory_resolves_symlinked_ancestors()
    {
        Assert.SkipUnless(!OperatingSystem.IsWindows(), "Creating directory symlinks may require Windows privileges.");
        var directory = CreateTempDirectory();
        try
        {
            var target = Directory.CreateDirectory(Path.Combine(directory.FullName, "target"));
            var nested = Directory.CreateDirectory(Path.Combine(target.FullName, "nested"));
            var link = Directory.CreateSymbolicLink(Path.Combine(directory.FullName, "link"), target.FullName);

            Assert.Equal(nested.FullName, ResolveDirectory(new DirectoryInfo(Path.Combine(link.FullName, "nested"))));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static DirectoryInfo CreateTempDirectory() => new(ResolveDirectory(Directory.CreateTempSubdirectory()));

    private static string ResolveDirectory(DirectoryInfo directory)
    {
        if (directory.Parent is null)
            return directory.FullName;

        var path = Path.Combine(ResolveDirectory(directory.Parent), directory.Name);
        return new DirectoryInfo(path).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? path;
    }

    private static Task<(int ExitCode, string Output, string Error)> RunAsync(DirectoryInfo directory, params string[] args) =>
        RunAsync(directory, limitFileSize: false, args);

    private static async Task<(int ExitCode, string Output, string Error)> RunAsync(DirectoryInfo directory, bool limitFileSize, params string[] args)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var token = timeout.Token;
        var startInfo = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            WorkingDirectory = directory.FullName,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        if (limitFileSize)
        {
            startInfo.Environment["LC_ALL"] = "C";
            startInfo.Environment["DOTNET_STARTUP_HOOKS"] = typeof(StartupHook).Assembly.Location;
        }

        startInfo.ArgumentList.Add(typeof(MirrorCommand).Assembly.Location);
        foreach (var argument in args)
            startInfo.ArgumentList.Add(argument);

        using var process = Process.Start(startInfo)!;
        var stdout = process.StandardOutput.ReadToEndAsync(token);
        var stderr = process.StandardError.ReadToEndAsync(token);
        try
        {
            await process.WaitForExitAsync(token);
            return (process.ExitCode, await stdout, await stderr);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(CancellationToken.None);
            throw;
        }
    }
}
