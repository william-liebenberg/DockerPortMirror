using System.CommandLine;
using DockerPortMirror.Cli;

namespace DockerPortMirror.Tests.Cli;

public sealed class MirrorCommandMapTests
{
    [Fact]
    public async Task Repeated_maps_emit_configuration_keys()
    {
        var result = await InvokeAsync("--map", "5432:15432", "--map", "8080:18080", "--map", "1:65535");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(
            new Dictionary<string, string?> { ["Maps:5432"] = "15432", ["Maps:8080"] = "18080", ["Maps:1"] = "65535" },
            result.CommandLine!.ToConfiguration().ToDictionary());
    }

    [Fact]
    public async Task Maps_can_be_combined_with_profile_and_preview_options()
    {
        var result = await InvokeAsync("--profile", "office", "--dry-run", "--json", "--map", "5432:15432");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("office", result.CommandLine!.Profile);
        Assert.True(result.CommandLine.DryRun);
        Assert.True(result.CommandLine.Json);
        Assert.Equal("15432", result.CommandLine.ToConfiguration().ToDictionary()["Maps:5432"]);
    }

    [Theory]
    [InlineData("--map")]
    [InlineData("--map", "5432:15432", "--map")]
    [InlineData("--map", "--map", "5432:15432")]
    [InlineData("--map", "5432")]
    [InlineData("--map", "5432:")]
    [InlineData("--map", ":15432")]
    [InlineData("--map", "5432:15432:25432")]
    [InlineData("--map", "05432:15432")]
    [InlineData("--map", "5432:+15432")]
    [InlineData("--map", " 5432:15432")]
    [InlineData("--map", "5432:15432 ")]
    [InlineData("--map", "0:15432")]
    [InlineData("--map", "5432:65536")]
    public async Task Invalid_maps_fail_without_running(params string[] args)
    {
        var result = await InvokeAsync(args);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Null(result.CommandLine);
        Assert.Contains("--map", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Duplicate_remote_port_is_identified()
    {
        var result = await InvokeAsync("--map", "5432:15432", "--map", "5432:25432");

        Assert.NotEqual(0, result.ExitCode);
        Assert.Null(result.CommandLine);
        Assert.Contains("Remote port 5432 is specified more than once with --map", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Help_describes_repeatable_mapping_syntax()
    {
        var result = await InvokeAsync("--help");

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("--map <remote:local>", result.Output, StringComparison.Ordinal);
        Assert.Contains("Repeat for each mapping", result.Output, StringComparison.Ordinal);
    }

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
}
