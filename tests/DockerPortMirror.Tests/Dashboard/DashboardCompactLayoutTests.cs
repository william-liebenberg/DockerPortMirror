using DockerPortMirror.Cli;
using DockerPortMirror.Dashboard;
using DockerPortMirror.Mirroring;
using Microsoft.Extensions.Logging;
using Spectre.Console.Rendering;
using Spectre.Console.Testing;

namespace DockerPortMirror.Tests.Dashboard;

public sealed class DashboardCompactLayoutTests
{
    [Theory]
    [InlineData(24, 1, 1, 0)]
    [InlineData(24, 2, 2, 0)]
    [InlineData(24, 3, 1, 2)]
    [InlineData(23, 1, 1, 0)]
    [InlineData(23, 3, 1, 0)]
    public void Short_80_column_dashboard_shows_port_status_and_three_log_messages(int height, int portCount, int visiblePorts, int summarizedPorts)
    {
        const int width = 80;
        var now = new DateTimeOffset(2026, 1, 1, 10, 41, 30, TimeSpan.Zero);
        var ports = Enumerable.Range(5432, portCount)
            .Select(port => new PortStatus(port, "postgres", $"127.0.0.1:{port}", "me@dockerhost", PortState.Open, null, null))
            .ToArray();
        var snapshot = new MirrorSnapshot(null, true, null, ports);
        var messages = new[] { "First message", "Second message", "Third message" };
        var log = messages.Select(message => new LogLine(now, LogLevel.Information, 0, message)).ToArray();
        var punchline = new DashboardPunchline(
            "Every published port, mirrored to localhost, as containers come and go.",
            "Keep Docker on the Mac and Aspire on Windows. The dashboard links still work.");
        using var console = new TestConsole().Width(width).Height(height).SupportsUnicode(true);

        console.Write(DashboardView.Render(new MirrorOptions(), snapshot, log, now, console.Profile, punchline));

        var lines = console.Lines.Select(line => line.TrimEnd()).ToArray();
        Assert.Equal(height - 1, lines.Length);
        Assert.All(lines, line => Assert.True(new Segment(line).CellCount() <= width, line));
        var general = Array.IndexOf(lines, punchline.General);
        Assert.True(general >= 0);
        Assert.Equal(punchline.Aspire, lines[general + 1]);
        Assert.Equal("Repository: https://github.com/william-liebenberg/DockerPortMirror", lines[general + 2]);
        Assert.Matches(@"^Author: William Liebenberg\s+License: MIT$", lines[general + 3]);

        var portsHeader = Array.FindIndex(lines, line => line.Contains($"Mirrored ports ({portCount})", StringComparison.Ordinal));
        var logHeader = Array.FindIndex(lines, line => line.StartsWith("╭─Log─", StringComparison.Ordinal));
        Assert.True(general + 3 < portsHeader && portsHeader < logHeader);
        var portRows = lines[portsHeader..logHeader];
        Assert.Equal(visiblePorts, portRows.Count(line => line.Contains("● open", StringComparison.Ordinal)));
        foreach (var port in ports.Take(visiblePorts))
        {
            Assert.Contains(portRows, line => line.Contains($"localhost:{port.LocalPort}", StringComparison.Ordinal)
                && line.Contains("● open", StringComparison.Ordinal));
        }

        if (summarizedPorts > 0)
            Assert.Contains(portRows, line => line.Contains($"+{summarizedPorts} more ports", StringComparison.Ordinal));
        else
            Assert.DoesNotContain(portRows, line => line.Contains("more ports", StringComparison.Ordinal));
        for (var i = 0; i < messages.Length; i++)
            Assert.Contains(messages[i], lines[logHeader + 1 + i], StringComparison.Ordinal);
    }
}
