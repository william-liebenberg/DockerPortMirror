using DockerPortMirror.Cli;
using DockerPortMirror.Dashboard;
using DockerPortMirror.Docker;
using DockerPortMirror.Mirroring;
using DockerPortMirror.Ssh;
using Microsoft.Extensions.Logging;
using Spectre.Console.Rendering;
using Spectre.Console.Testing;

namespace DockerPortMirror.Tests.Dashboard;

public sealed class PortMappingDashboardTests
{
    private static readonly PortStatus Mapped = new(15432, "postgres", "127.0.0.1:5432", "me@dockerhost", PortState.Open, null, null, 5432);
    private static readonly PortStatus Unmapped = new(15432, "postgres", "127.0.0.1:15432", "me@dockerhost", PortState.Open, null, null);

    [Fact]
    public void Mapped_port_shows_distinct_local_and_remote_endpoints()
    {
        using var console = new TestConsole().Width(90).Height(40).SupportsUnicode(true);
        var endpoint = new DockerEndpoint("remote", "ssh://me@dockerhost", new SshTarget("me@dockerhost"));
        var snapshot = new MirrorSnapshot(endpoint, true, null, [Mapped]);

        console.Write(DashboardView.Render(new MirrorOptions(), snapshot, [], DateTimeOffset.UnixEpoch, console.Profile,
            new DashboardPunchline("Remote Docker, local ports.", "Aspire on Windows, Docker on the Mac.")));

        Assert.Matches(@"postgres\s+localhost:15432\s+127\.0\.0\.1:5432\s+● open", console.Output);
    }

    [Theory]
    [InlineData(20)]
    [InlineData(32)]
    public void Narrow_dashboard_shows_remote_endpoint_under_the_remapped_forward(int width)
    {
        using var console = new TestConsole().Width(width).Height(40).SupportsUnicode(true);
        var snapshot = new MirrorSnapshot(null, true, null, [Mapped, Unmapped]);

        console.Write(DashboardView.Render(new MirrorOptions(), snapshot, [], DateTimeOffset.UnixEpoch, console.Profile,
            new DashboardPunchline("Remote Docker, local ports.", "Aspire on Windows, Docker on the Mac.")));

        var lines = console.Lines.ToArray();
        var destination = Array.FindIndex(lines, line => line.Contains("127.0.0.1:5432", StringComparison.Ordinal));
        Assert.True(destination > 0);
        Assert.Matches(@"15432\s+\S+\s+● open", lines[destination - 1]);
        Assert.Contains("15432 ● open", lines[destination + 1], StringComparison.Ordinal);
        Assert.DoesNotContain("127.0.0.1:15432", console.Output, StringComparison.Ordinal);
        Assert.All(lines, line => Assert.True(new Segment(line).CellCount() <= width, line));
    }

    [Fact]
    public void Short_dashboard_keeps_both_port_numbers_in_a_single_summary_line()
    {
        const int height = 23;
        using var console = new TestConsole().Width(80).Height(height).SupportsUnicode(true);
        var snapshot = new MirrorSnapshot(null, true, null, [Mapped, Unmapped]);
        var now = DateTimeOffset.UnixEpoch;
        var messages = new[] { "First message", "Second message", "Third message" };
        var log = messages.Select(message => new LogLine(now, LogLevel.Information, 0, message)).ToArray();
        var punchline = new DashboardPunchline(
            "Every published port, mirrored to localhost, as containers come and go.",
            "Keep Docker on the Mac and Aspire on Windows. The dashboard links still work.");

        console.Write(DashboardView.Render(new MirrorOptions(), snapshot, log, now, console.Profile, punchline));

        Assert.Contains("15432>5432 postgres ● open", console.Output, StringComparison.Ordinal);
        Assert.Equal(height - 1, console.Lines.Count);
        Assert.All(messages, message => Assert.Contains(message, console.Output, StringComparison.Ordinal));
    }
}
