using System.Globalization;
using System.Text.Json;
using DockerPortMirror.Cli;
using DockerPortMirror.Diagnostics;
using DockerPortMirror.Docker;
using DockerPortMirror.Mirroring;
using DockerPortMirror.Processes;
using DockerPortMirror.Tests.Fakes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DockerPortMirror.Tests.Cli;

[Collection(nameof(ConsoleEncodingTests))]
public sealed class MirrorPreviewTests
{
    private const string Inspect = "docker context inspect remote";
    private const string Endpoint = """[{"Endpoints":{"docker":{"Host":"ssh://me@host"}}}]""";
    private const string Resolve = "ssh -G me@host";
    private const string Query = $"docker --context remote ps --format {DockerCliPortSource.Format}";
    private const string PublishedPorts = "web\t[2001:db8::2]:8443->443/tcp, 192.0.2.1:8080->80/tcp, " +
        "[::]:8080->80/tcp, 0.0.0.0:8080->80/tcp, 0.0.0.0:53->53/udp, 80/tcp\n" +
        "db\t127.0.0.1:5432->5432/tcp\n";

    [Fact]
    public async Task Human_plan_uses_current_context_and_lists_tunnels_by_port()
    {
        var runner = Discovery().On("docker context show", 0, "remote\n").On(Query, 0, PublishedPorts);
        var (exitCode, output, error) = await RunAsync(runner, new(DryRun: true));

        Assert.Equal(0, exitCode);
        Assert.Empty(error);
        Assert.Equal(["docker context show", Inspect, Resolve, Query], runner.Calls);
        Assert.Equal(
            ["Docker context: remote", "SSH target: me@host", "  127.0.0.1:5432 -> me@host -> 127.0.0.1:5432",
                "  127.0.0.1:8080 -> me@host -> 127.0.0.1:8080", "  127.0.0.1:8443 -> me@host -> [2001:db8::2]:8443"],
            output.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Preview_uses_root_and_command_line_maps_with_a_named_profile(bool json)
    {
        var runner = Discovery().On(Query, 0, PublishedPorts);
        const string config = """{"Maps":{"5432":"25432","8080":"18080"},"Profiles":{"office":{"Context":"remote"}}}""";
        var (exitCode, output, error) = await RunAsync(runner,
            new(DryRun: true, Json: json, Profile: "office", Maps: ["5432:15432"]), config);

        Assert.Equal(0, exitCode);
        Assert.Empty(error);
        if (json)
        {
            using var document = JsonDocument.Parse(output);
            Assert.Collection(document.RootElement.GetProperty("tunnels").EnumerateArray(),
                tunnel => AssertTunnel(tunnel, "127.0.0.1:8443", "[2001:db8::2]:8443"),
                tunnel => AssertTunnel(tunnel, "127.0.0.1:15432", "127.0.0.1:5432"),
                tunnel => AssertTunnel(tunnel, "127.0.0.1:18080", "127.0.0.1:8080"));
        }
        else
        {
            Assert.Contains("127.0.0.1:15432 -> me@host -> 127.0.0.1:5432", output, StringComparison.Ordinal);
            Assert.Contains("127.0.0.1:18080 -> me@host -> 127.0.0.1:8080", output, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Json_plan_matches_forwarding_and_has_no_diagnostics_on_stdout(bool verbose)
    {
        const string target = "ssh://you@override:2222";
        var runner = Discovery().On($"ssh -G {target}", 0).On(Query, 0, PublishedPorts);
        var (exitCode, output, error) = await RunAsync(runner,
            new(Context: "remote", SshTarget: $" {target} ", BindAddress: "localhost", Verbose: verbose, DryRun: true, Json: true));

        Assert.Equal(0, exitCode);
        Assert.Equal([Inspect, $"ssh -G {target}", Query], runner.Calls);
        if (verbose)
            Assert.Contains(Query, error, StringComparison.Ordinal);
        else
            Assert.Empty(error);

        using var json = JsonDocument.Parse(output);
        var plan = json.RootElement;
        Assert.Equal(3, plan.EnumerateObject().Count());
        Assert.Equal("remote", plan.GetProperty("context").GetString());
        Assert.Equal(target, plan.GetProperty("sshTarget").GetString());
        Assert.Collection(plan.GetProperty("tunnels").EnumerateArray(),
            tunnel => AssertTunnel(tunnel, "localhost:5432", "127.0.0.1:5432"),
            tunnel => AssertTunnel(tunnel, "localhost:8080", "127.0.0.1:8080"),
            tunnel => AssertTunnel(tunnel, "localhost:8443", "[2001:db8::2]:8443"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Empty_preview_is_successful(bool json)
    {
        var runner = Discovery().On(Query, 0);
        var (exitCode, output, error) = await RunAsync(runner, new(Context: "remote", DryRun: true, Json: json));

        Assert.Equal(0, exitCode);
        Assert.Empty(error);
        Assert.Equal([Inspect, Resolve, Query], runner.Calls);
        if (json)
        {
            using var document = JsonDocument.Parse(output);
            Assert.Empty(document.RootElement.GetProperty("tunnels").EnumerateArray());
        }
        else
            Assert.Contains("No tunnels planned.", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(Inspect)]
    [InlineData(Resolve)]
    [InlineData(Query)]
    public async Task Discovery_failure_reports_an_error_without_a_plan(string failingCommand)
    {
        var runner = Discovery().On(Query, 0).On(failingCommand, 1, PublishedPorts, "command failed");
        var (exitCode, output, error) = await RunAsync(runner, new(Context: "remote", DryRun: true, Json: true));

        Assert.Equal(1, exitCode);
        Assert.Empty(output);
        Assert.Contains("command failed", error, StringComparison.Ordinal);
        Assert.Equal(failingCommand, runner.Calls[^1]);
    }

    [Theory]
    [InlineData("""{"PollSeconds":0}""", "poll interval")]
    [InlineData("""{"BindAddress":"0.0.0.0"}""", "bind address")]
    [InlineData("""{"PollSeconds":"invalid"}""", "PollSeconds")]
    [InlineData("""{"Maps":"5432:15432"}""", "Maps must be a dictionary")]
    [InlineData("""{"Maps":{"5432":{"unexpected":"15432"}}}""", "5432:")]
    [InlineData("not json", "configuration")]
    public async Task Invalid_configuration_fails_before_discovery(string config, string diagnostic)
    {
        var runner = new FakeProcessRunner();
        var (exitCode, output, error) = await RunAsync(runner, new(Context: "remote", DryRun: true), config);

        Assert.Equal(1, exitCode);
        Assert.Empty(output);
        Assert.Contains(diagnostic, error, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(runner.Calls);
    }

    [Theory]
    [InlineData("""{"Maps":"5432:15432","Profiles":{"office":{}}}""")]
    [InlineData("""{"Maps":{"5432":{"unexpected":"15432"}},"Profiles":{"office":{}}}""")]
    public async Task Named_profile_rejects_invalid_root_mappings(string config)
    {
        var runner = new FakeProcessRunner();
        var (exitCode, output, error) = await RunAsync(runner, new(Profile: "office", DryRun: true), config);

        Assert.Equal(1, exitCode);
        Assert.Empty(output);
        Assert.Contains("Maps", error, StringComparison.Ordinal);
        Assert.Empty(runner.Calls);
    }

    [Fact]
    public async Task Command_line_wins_over_environment_which_wins_over_file()
    {
        const string key = MirrorConfiguration.EnvironmentPrefix + "Context";
        var original = Environment.GetEnvironmentVariable(key);
        Environment.SetEnvironmentVariable(key, "environment");
        try
        {
            const string environmentQuery = $"docker --context environment ps --format {DockerCliPortSource.Format}";
            var runner = Discovery().On(Query, 0, PublishedPorts)
                .On("docker context inspect environment", 0, Endpoint).On(environmentQuery, 0, PublishedPorts);
            const string config = """{"Context":"file","BindAddress":"localhost"}""";

            var environment = await RunAsync(runner, new(DryRun: true), config);
            Assert.Equal(0, environment.ExitCode);
            Assert.Contains("Docker context: environment", environment.Output, StringComparison.Ordinal);
            Assert.Contains("localhost:5432", environment.Output, StringComparison.Ordinal);
            Assert.Equal(["docker context inspect environment", Resolve, environmentQuery], runner.Calls);

            runner.Calls.Clear();
            var commandLine = await RunAsync(runner, new(Context: "remote", BindAddress: "127.0.0.1", DryRun: true), config);
            Assert.Equal(0, commandLine.ExitCode);
            Assert.Contains("Docker context: remote", commandLine.Output, StringComparison.Ordinal);
            Assert.Contains("127.0.0.1:5432", commandLine.Output, StringComparison.Ordinal);
            Assert.Equal([Inspect, Resolve, Query], runner.Calls);
        }
        finally
        {
            Environment.SetEnvironmentVariable(key, original);
        }
    }

    private static FakeProcessRunner Discovery() => new FakeProcessRunner().On(Inspect, 0, Endpoint).On(Resolve, 0);

    private static void AssertTunnel(JsonElement tunnel, string localBind, string remoteAddress)
    {
        Assert.Equal(2, tunnel.EnumerateObject().Count());
        Assert.Equal(localBind, tunnel.GetProperty("localBind").GetString());
        Assert.Equal(remoteAddress, tunnel.GetProperty("remoteAddress").GetString());
    }

    private static async Task<(int ExitCode, string Output, string Error)> RunAsync(
        FakeProcessRunner runner, MirrorCommandLine commandLine, string config = "{}")
    {
        var configFile = Path.GetTempFileName();
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var originalOutput = Console.Out;
        var originalError = Console.Error;
        var tunnels = new FakeTunnelFactory();
        try
        {
            await File.WriteAllTextAsync(configFile, config, TestContext.Current.CancellationToken);
            Console.SetOut(output);
            Console.SetError(error);
            var exitCode = await MirrorPreview.RunAsync(commandLine with { ConfigFile = new FileInfo(configFile) },
                Console.Out, Console.Error, TestContext.Current.CancellationToken, services =>
                {
                    Assert.DoesNotContain(services, service => service.ServiceType == typeof(IHostedService));
                    services.AddSingleton<ITunnelFactory>(tunnels);
                    services.AddSingleton<IProcessRunner>(provider =>
                        new LoggingProcessRunner(runner, provider.GetRequiredService<ILogger<LoggingProcessRunner>>()));
                });
            Assert.Empty(tunnels.Attempts);
            return (exitCode, output.ToString(), error.ToString());
        }
        finally
        {
            Console.SetOut(originalOutput);
            Console.SetError(originalError);
            File.Delete(configFile);
        }
    }

    private sealed class LoggingProcessRunner(FakeProcessRunner runner, ILogger logger) : IProcessRunner
    {
        public Task<ProcessResult> RunAsync(string fileName, IReadOnlyList<string> arguments, TimeSpan timeout,
            CancellationToken cancellationToken)
        {
            var commandLine = string.Join(' ', arguments);
            Log.CommandRunning(logger, fileName, commandLine);
            return runner.RunAsync(fileName, arguments, timeout, cancellationToken);
        }
    }
}
