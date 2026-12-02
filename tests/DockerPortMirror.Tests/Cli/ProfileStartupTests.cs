using System.Diagnostics;
using DockerPortMirror.Cli;
using DockerPortMirror.Dashboard;

namespace DockerPortMirror.Tests.Cli;

public sealed class ProfileStartupTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory();

    [Theory]
    [InlineData("""{"Profiles":{"other":{"Context":"remote"}}}""", "Unknown profile 'office'")]
    [InlineData("""{"Profiles":{"office:Context":"remote"}}""", "Unknown profile 'office'")]
    [InlineData("""{"Profiles:office:Context":"remote"}""", "Unknown profile 'office'")]
    [InlineData("""{"Profiles":{"office":[{"Context":"remote"}]}}""", "Profile 'office'", "must be a JSON object")]
    [InlineData("""{"Profiles":{"office":[]}}""", "Profile 'office'", "must be a JSON object")]
    [InlineData("""{"Profiles":{"office":null}}""", "Profile 'office'", "must be a JSON object")]
    [InlineData("""{"Profiles":{"office":"remote"}}""", "Profile 'office'", "must be a JSON object")]
    [InlineData("""{"Profiles":{"office":{"Context":"one"},"Office":{"SshTarget":"two"}}}""", "Invalid configuration")]
    [InlineData("""{"Profiles":{"office":{"Context":["remote"]}}}""", "Field 'Context' in profile 'office'", "not an object or array")]
    [InlineData("""{"Profiles":{"office":{"SshTarget":{"Host":"remote"}}}}""", "Field 'SshTarget' in profile 'office'", "not an object or array")]
    [InlineData("""{"Profiles":{"office":{"BindAddress":{}}}}""", "Field 'BindAddress' in profile 'office'", "not an object or array")]
    [InlineData("""{"Profiles":{"office":{"PollSeconds":[]}}}""", "Field 'PollSeconds' in profile 'office'", "not an object or array")]
    [InlineData("""{"Profiles":{"office":{"BindAddress":"0.0.0.0"}}}""", "bind address must be")]
    [InlineData("""{"Profiles":{"office":{"BindAddress":null}}}""", "bind address must be")]
    [InlineData("""{"Profiles":{"office":{"PollSeconds":0}}}""", "poll interval must be")]
    [InlineData("""{"Profiles":{"office":{"PollSeconds":null}}}""", "poll interval must be")]
    [InlineData("""{"Profiles":{"office":{"PollSeconds":"not an integer"}}}""", "Invalid configuration")]
    [InlineData("not JSON", "Invalid configuration")]
    public async Task Profile_errors_exit_before_mirroring(string json, string message, string? detail = null)
    {
        File.WriteAllText(Path.Combine(_directory.FullName, "config.json"), json);
        var result = await RunAsync("--config", "config.json", "--profile", "office", "--verbose");

        AssertStartupError(result, message, detail);
    }

    [Fact]
    public async Task Named_profile_without_a_default_file_exits_before_mirroring()
    {
        // Windows resolves the roaming folder via the OS, not the child's environment. Never
        // modify an existing user configuration just to exercise the missing-file branch.
        if (OperatingSystem.IsWindows())
            Assert.SkipWhen(Path.Exists(MirrorConfiguration.DefaultConfigFile), "The user already has a default configuration file.");

        var result = await RunAsync("--profile", "office", "--verbose");

        AssertStartupError(result, "Unknown profile 'office'", OperatingSystem.IsWindows()
            ? MirrorConfiguration.DefaultConfigFile
            : _directory.FullName);
    }

    [Fact]
    public async Task Generate_theme_bypasses_profile_selection_and_mirroring_configuration()
    {
        File.WriteAllText(Path.Combine(_directory.FullName, "config.json"), "not JSON");
        var (exitCode, output, error) = await RunAsync("--generate-theme", "--profile", "missing", "--config", "config.json");

        Assert.Equal(0, exitCode);
        Assert.Empty(output);
        Assert.Empty(error);
        Assert.Equal(DashboardTheme.Default, DashboardTheme.Load(new FileInfo(Path.Combine(_directory.FullName, "theme.json"))));
    }

    private static void AssertStartupError((int ExitCode, string Output, string Error) result, string message, string? detail)
    {
        var (exitCode, output, error) = result;
        Assert.Equal(1, exitCode);
        Assert.Contains("ERROR: ", error, StringComparison.Ordinal);
        Assert.Contains(message, error, StringComparison.Ordinal);
        if (detail is not null)
            Assert.Contains(detail, error, StringComparison.Ordinal);
        // With --verbose, ProcessRunner logs each command before attempting to start it.
        Assert.DoesNotContain("Running: ", output + error, StringComparison.Ordinal);
    }

    private async Task<(int ExitCode, string Output, string Error)> RunAsync(params string[] args)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var token = timeout.Token;
        var startInfo = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            WorkingDirectory = _directory.FullName,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var key in startInfo.Environment.Keys.Where(key => key.StartsWith(MirrorConfiguration.EnvironmentPrefix, StringComparison.OrdinalIgnoreCase)).ToArray())
            startInfo.Environment.Remove(key);
        if (!OperatingSystem.IsWindows())
        {
            startInfo.Environment["HOME"] = _directory.FullName;
            startInfo.Environment["XDG_CONFIG_HOME"] = _directory.FullName;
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

    public void Dispose() => _directory.Delete(recursive: true);
}
