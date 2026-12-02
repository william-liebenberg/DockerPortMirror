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

    [Theory]
    [InlineData(50)]
    [InlineData(90)]
    public void Mapped_port_shows_distinct_local_and_remote_endpoints_in_the_table(int width)
    {
        using var console = new TestConsole().Width(width).Height(40).SupportsUnicode(true);
        var endpoint = new DockerEndpoint("remote", "ssh://me@dockerhost", new SshTarget("me@dockerhost"));
        var snapshot = new MirrorSnapshot(endpoint, true, null, [Mapped]);

        console.Write(DashboardView.Render(new MirrorOptions(), snapshot, [], DateTimeOffset.UnixEpoch, console.Profile,
            new DashboardPunchline("Remote Docker, local ports.", "Aspire on Windows, Docker on the Mac.")));

        Assert.Matches(@"postgres\s+localhost:15432\s+127\.0\.0\.1:5432\s+● open", console.Output);
    }

    [Theory]
    [InlineData(20, "15432")]
    [InlineData(32, "15432")]
    [InlineData(40, "localhost:15432")]
    public void Dashboard_stacks_the_mapped_destination_when_the_table_does_not_fit(int width, string local)
    {
        using var console = new TestConsole().Width(width).Height(40).SupportsUnicode(true);
        var snapshot = new MirrorSnapshot(null, true, null, [Mapped, Unmapped]);

        console.Write(DashboardView.Render(new MirrorOptions(), snapshot, [], DateTimeOffset.UnixEpoch, console.Profile,
            new DashboardPunchline("Remote Docker, local ports.", "Aspire on Windows, Docker on the Mac.")));

        var lines = console.Lines.ToArray();
        var destination = Array.FindIndex(lines, line => line.Contains("127.0.0.1:5432", StringComparison.Ordinal));
        Assert.True(destination > 0);
        Assert.Matches($@" {local}\s+\S+\s+● open", lines[destination - 1]);
        Assert.Contains($"{local} ● open", lines[destination + 1], StringComparison.Ordinal);
        Assert.DoesNotContain("127.0.0.1:15432", console.Output, StringComparison.Ordinal);
        Assert.All(lines, line => Assert.True(new Segment(line).CellCount() <= width, line));
    }

    [Theory]
    [InlineData(40)]
    [InlineData(50)]
    public void Retrying_mapping_keeps_endpoints_countdown_and_failure_reason(int width)
    {
        using var console = new TestConsole().Width(width).Height(40).SupportsUnicode(true);
        var now = DateTimeOffset.UnixEpoch;
        var retrying = Mapped with { State = PortState.Retrying, Reason = "Address already in use", RetryAt = now.AddSeconds(7) };
        var snapshot = new MirrorSnapshot(null, true, null, [retrying, Unmapped]);

        console.Write(DashboardView.Render(new MirrorOptions(), snapshot, [], now, console.Profile,
            new DashboardPunchline("Remote Docker, local ports.", "Aspire on Windows, Docker on the Mac.")));

        var lines = console.Lines.ToArray();
        var destination = Array.FindIndex(lines, line => line.Contains("127.0.0.1:5432", StringComparison.Ordinal));
        Assert.True(destination > 0);
        Assert.Matches(@"localhost:15432\s+\S+\s+✗ retry in 7s", lines[destination - 1]);
        Assert.Contains("Address already in use", lines[destination + 1], StringComparison.Ordinal);
        Assert.Contains("localhost:15432 ● open", lines[destination + 2], StringComparison.Ordinal);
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

    [Theory]
    [InlineData(true, 0, "✗ retrying")]
    [InlineData(true, 10, "✗ retry in 10s")]
    [InlineData(true, 60, "✗ retry in 60s")]
    [InlineData(false, 0, "x retrying")]
    [InlineData(false, 10, "x retry in 10s")]
    [InlineData(false, 60, "x retry in 60s")]
    public void Narrow_short_dashboard_puts_the_retry_status_on_its_own_line(bool unicode, int seconds, string status)
    {
        const int width = 20;
        var now = DateTimeOffset.UnixEpoch;
        var punchline = new DashboardPunchline("Remote Docker", "Local ports");
        var options = new MirrorOptions();
        string[] messages = ["First", "Second", "Third"];
        var log = messages.Select(message => new LogLine(now, LogLevel.Information, 0, message)).ToArray();
        using var baseline = new TestConsole().Width(width).Height(40).SupportsUnicode(unicode);
        baseline.Write(DashboardView.Render(options, MirrorSnapshot.Empty, log, now, baseline.Profile, punchline));
        // Leave only one row in the normal port budget, plus the frame's spare line.
        var height = baseline.Lines.Count + 1;
        using var console = new TestConsole().Width(width).Height(height).SupportsUnicode(unicode);
        var retrying = new PortStatus(65534, "web", "127.0.0.1:65535", "", PortState.Retrying, "Address already in use", now.AddSeconds(seconds), 65535);
        var snapshot = new MirrorSnapshot(null, true, null, [retrying]);

        console.Write(DashboardView.Render(options, snapshot, log, now, console.Profile, punchline));

        var lines = console.Lines.ToArray();
        var pair = Array.FindIndex(lines, line => line.Contains("65534>65535 web", StringComparison.Ordinal));
        Assert.True(pair >= 0);
        Assert.Equal(status, lines[pair + 1].Trim('│', '|', ' '));
        Assert.Equal(height, lines.Length);
        Assert.All(messages, message => Assert.Contains(message, console.Output, StringComparison.Ordinal));
        Assert.All(lines, line => Assert.True(new Segment(line).CellCount() <= width, line));
    }

    [Theory]
    [InlineData(true, 0, 0, "✗due")]
    [InlineData(true, 0, 1, "✗due")]
    [InlineData(true, 0, 2, "✗ retrying")]
    [InlineData(true, 60, 0, "✗60s")]
    [InlineData(true, 60, 1, "✗60s")]
    [InlineData(true, 60, 2, "✗ retry in 60s")]
    [InlineData(false, 0, 0, "xdue")]
    [InlineData(false, 0, 1, "xdue")]
    [InlineData(false, 0, 2, "x retrying")]
    [InlineData(false, 60, 0, "x60s")]
    [InlineData(false, 60, 1, "x60s")]
    [InlineData(false, 60, 2, "x retry in 60s")]
    public void Narrow_multiport_dashboard_preserves_logs_and_counts_hidden_ports_when_there_is_room(bool unicode, int seconds, int extraRows, string status)
    {
        const int width = 20;
        var now = DateTimeOffset.UnixEpoch;
        var punchline = new DashboardPunchline("Remote Docker", "Local ports");
        var options = new MirrorOptions();
        string[] messages = ["Older", "First", "Second", "Third"];
        var log = messages.Select(message => new LogLine(now, LogLevel.Information, 0, message)).ToArray();
        using var baseline = new TestConsole().Width(width).Height(40).SupportsUnicode(unicode);
        baseline.Write(DashboardView.Render(options, MirrorSnapshot.Empty, log[1..], now, baseline.Profile, punchline));
        // The baseline is the height needed for one port row and three logs, with no spare row.
        var height = baseline.Lines.Count + extraRows;
        using var console = new TestConsole().Width(width).Height(height).SupportsUnicode(unicode);
        var retrying = new PortStatus(65534, "api", "127.0.0.1:65535", "", PortState.Retrying, "Address already in use", now.AddSeconds(seconds), 65535);
        var snapshot = new MirrorSnapshot(null, true, null, [retrying, Mapped, Unmapped]);

        console.Write(DashboardView.Render(options, snapshot, log, now, console.Profile, punchline));

        var lines = console.Lines.ToArray();
        var pair = Array.FindIndex(lines, line => line.Contains("65534>65535", StringComparison.Ordinal));
        Assert.True(pair >= 0);
        if (extraRows == 2)
            Assert.Equal(status, lines[pair + 1].Trim('│', '|', ' '));
        else
            Assert.Contains($"65534>65535 {status}", lines[pair], StringComparison.Ordinal);
        if (extraRows > 0)
            Assert.Contains("+2 more ports", lines[pair + extraRows], StringComparison.Ordinal);
        else
            Assert.DoesNotContain("more ports", console.Output, StringComparison.Ordinal);
        Assert.Equal(height, lines.Length);
        Assert.DoesNotContain(messages[0], console.Output, StringComparison.Ordinal);
        Assert.All(messages[1..], message => Assert.Contains(message, console.Output, StringComparison.Ordinal));
        Assert.All(lines, line => Assert.True(new Segment(line).CellCount() <= width, line));
    }
}
