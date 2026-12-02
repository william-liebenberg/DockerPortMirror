using System.CommandLine;
using DockerPortMirror.Cli;

namespace DockerPortMirror.Tests.Cli;

public sealed class MirrorCommandTests
{
    private static async Task<(int ExitCode, MirrorCommandLine? CommandLine, string Output, string Error)> InvokeAsync(params string[] args)
    {
        MirrorCommandLine? captured = null;
        var command = MirrorCommand.Create((commandLine, _) =>
        {
            captured = commandLine;
            return Task.FromResult(0);
        });
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exitCode = await command.Parse(args).InvokeAsync(new InvocationConfiguration { Output = output, Error = error });
        return (exitCode, captured, output.ToString(), error.ToString());
    }

    [Fact]
    public async Task No_options_leave_everything_to_configuration()
    {
        var (exitCode, commandLine, _, _) = await InvokeAsync();

        Assert.Equal(0, exitCode);
        Assert.Equal(new MirrorCommandLine(), commandLine);
        Assert.Empty(commandLine!.ToConfiguration());
    }

    [Fact]
    public async Task Options_are_parsed()
    {
        var (_, commandLine, _, _) = await InvokeAsync("--context", "mac", "--ssh-target", "me@host", "--bind", "localhost", "--poll", "5", "--verbose");

        Assert.Equal(new MirrorCommandLine("mac", "me@host", "localhost", 5, true), commandLine);
        Assert.Equal(
            new Dictionary<string, string?>
            {
                ["Context"] = "mac",
                ["SshTarget"] = "me@host",
                ["BindAddress"] = "localhost",
                ["PollSeconds"] = "5",
                ["Verbose"] = "True",
            },
            commandLine!.ToConfiguration().ToDictionary());
    }

    [Fact]
    public async Task No_dashboard_is_parsed()
    {
        var (exitCode, commandLine, _, _) = await InvokeAsync("--no-dashboard");

        Assert.Equal(0, exitCode);
        Assert.Equal(new MirrorCommandLine(NoDashboard: true), commandLine);
        Assert.Equal(
            new Dictionary<string, string?> { ["NoDashboard"] = "True" },
            commandLine!.ToConfiguration().ToDictionary());
    }

    [Fact]
    public async Task Profile_is_parsed_but_not_merged_into_configuration()
    {
        var (exitCode, commandLine, _, _) = await InvokeAsync("--profile", "Office Host");

        Assert.Equal(0, exitCode);
        Assert.Equal(new MirrorCommandLine(Profile: "Office Host"), commandLine);
        Assert.Empty(commandLine!.ToConfiguration());
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("office:backup")]
    public async Task Invalid_profile_names_fail_without_running(string name)
    {
        var (exitCode, commandLine, _, error) = await InvokeAsync("--profile", name);

        Assert.NotEqual(0, exitCode);
        Assert.Null(commandLine);
        Assert.Contains("--profile", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Theme_is_parsed_but_not_merged_into_configuration()
    {
        var path = Path.GetTempFileName();
        try
        {
            var (exitCode, commandLine, _, _) = await InvokeAsync("--theme", Path.GetRelativePath(Environment.CurrentDirectory, path));

            Assert.Equal(0, exitCode);
            Assert.Equal(path, commandLine?.ThemeFile?.FullName);
            Assert.Empty(commandLine!.ToConfiguration());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Generate_theme_is_parsed_but_not_merged_into_configuration()
    {
        var (exitCode, commandLine, _, _) = await InvokeAsync("--generate-theme");

        Assert.Equal(0, exitCode);
        Assert.Equal(new MirrorCommandLine(GenerateTheme: true), commandLine);
        Assert.Empty(commandLine!.ToConfiguration());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Generate_theme_and_theme_conflict_regardless_of_order(bool generateFirst)
    {
        var path = Path.GetTempFileName();
        try
        {
            var args = generateFirst ? new[] { "--generate-theme", "--theme", path } : ["--theme", path, "--generate-theme"];
            var (exitCode, commandLine, _, error) = await InvokeAsync(args);

            Assert.NotEqual(0, exitCode);
            Assert.Null(commandLine);
            Assert.Contains("--generate-theme cannot be combined with --theme", error, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Missing_theme_fails_without_running()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.json");
        var (exitCode, commandLine, _, error) = await InvokeAsync("--theme", path);

        Assert.NotEqual(0, exitCode);
        Assert.Null(commandLine);
        Assert.Contains(path, error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Preview_flags_are_invocation_only(bool json)
    {
        var (exitCode, commandLine, _, _) = await InvokeAsync(json ? ["--json", "--dry-run"] : ["--dry-run"]);

        Assert.Equal(0, exitCode);
        Assert.Equal(new MirrorCommandLine(DryRun: true, Json: json), commandLine);
        Assert.Empty(commandLine!.ToConfiguration());
    }

    [Theory]
    [InlineData("--poll", "0")]
    [InlineData("--poll", "abc")]
    [InlineData("--generate-theme", "--poll", "abc")]
    [InlineData("--bind", "0.0.0.0")]
    [InlineData("--unknown")]
    [InlineData("--config", "no-such-file.json")]
    [InlineData("--json")]
    [InlineData("--json", "--dry-run", "false")]
    [InlineData("--profile")]
    [InlineData("--profile", "office", "--profile", "travel")]
    public async Task Invalid_options_fail_without_running(params string[] args)
    {
        var (exitCode, commandLine, _, error) = await InvokeAsync(args);

        Assert.NotEqual(0, exitCode);
        Assert.Null(commandLine);
        Assert.NotEmpty(error);
    }

    [Fact]
    public async Task Help_lists_every_option()
    {
        var (exitCode, commandLine, output, _) = await InvokeAsync("--help");

        Assert.Equal(0, exitCode);
        Assert.Null(commandLine);
        foreach (var option in new[] { "--context", "--ssh-target", "--bind", "--poll", "--verbose", "--no-dashboard", "--config", "--dry-run", "--json", "--profile", "--theme", "--generate-theme", "--version" })
            Assert.Contains(option, output, StringComparison.Ordinal);
        Assert.Contains("flat settings", output, StringComparison.Ordinal);
        Assert.Contains("override the file", output, StringComparison.Ordinal);
    }
}
