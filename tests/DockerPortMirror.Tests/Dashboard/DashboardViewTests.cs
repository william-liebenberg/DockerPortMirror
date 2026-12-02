using System.Text.RegularExpressions;
using DockerPortMirror.Cli;
using DockerPortMirror.Dashboard;
using DockerPortMirror.Diagnostics;
using DockerPortMirror.Docker;
using DockerPortMirror.Mirroring;
using DockerPortMirror.Ssh;
using Microsoft.Extensions.Logging;
using Spectre.Console;
using Spectre.Console.Rendering;
using Spectre.Console.Testing;

namespace DockerPortMirror.Tests.Dashboard;

public sealed class DashboardViewTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 10, 41, 30, TimeSpan.Zero);
    private static readonly DashboardPunchline Punchline = new(
        "Remote Docker, local ports.",
        "Aspire on Windows, Docker on the Mac, localhost in between.");
    private const string RepositoryUrl = "https://github.com/william-liebenberg/DockerPortMirror";

    private static readonly DockerEndpoint Endpoint = new("remote", "ssh://me@dockerhost", new SshTarget("me@dockerhost"));

    private static PortStatus Open(int port, string container) =>
        new(port, container, $"127.0.0.1:{port}", "me@dockerhost", PortState.Open, null, null);

    private static PortStatus Retrying(int port, string container, string reason, double seconds) =>
        new(port, container, $"127.0.0.1:{port}", "", PortState.Retrying, reason, Now + TimeSpan.FromSeconds(seconds));

    private static LogLine Line(string text, LogLevel level = LogLevel.Information, int eventId = 0) => new(Now, level, eventId, text);

    private static string[] Render(MirrorSnapshot snapshot, IReadOnlyList<LogLine>? log = null, int width = 90, int height = 40, bool unicode = true)
    {
        using var console = new TestConsole().Width(width).Height(height).SupportsUnicode(unicode);
        console.Write(DashboardView.Render(new MirrorOptions(), snapshot, log ?? [], Now, console.Profile, Punchline));
        return console.Lines.Select(line => line.TrimEnd()).ToArray();
    }

    private static int IndexOf(string[] lines, string text) => Array.FindIndex(lines, line => line.Contains(text, StringComparison.Ordinal));

    private static int ConnectionIndex(string[] lines) =>
        Array.FindIndex(lines, line => line.StartsWith('╭'));

    [Fact]
    public void Colorless_banner_is_followed_by_the_punchlines_and_project_details_before_the_connection_panel()
    {
        using var expected = new TestConsole().Width(120);
        expected.Write(new FigletText("DockerPortMirror"));
        var figlet = expected.Lines.Select(line => line.TrimEnd()).ToArray();

        using var console = new TestConsole().Width(120).Colors(ColorSystem.NoColors).EmitAnsiSequences();
        console.Write(DashboardView.Render(new MirrorOptions(), MirrorSnapshot.Empty, [], Now, console.Profile, Punchline));

        var lines = console.Lines.Select(line => line.TrimEnd()).ToArray();
        Assert.Equal(figlet, lines[..figlet.Length]);
        Assert.Equal([
            Punchline.General, Punchline.Aspire, "Repository: " + RepositoryUrl, "Author: William Liebenberg", "License: MIT",
        ], lines[figlet.Length..(figlet.Length + 5)]);
        Assert.Contains(AppInfo.Name, lines[figlet.Length + 5], StringComparison.Ordinal);
        Assert.DoesNotContain("\x1b", console.Output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(8)]
    [InlineData(20)]
    [InlineData(40)]
    public void Project_information_wraps_at_the_terminal_width_without_losing_text(int width)
    {
        var lines = Render(MirrorSnapshot.Empty, width: width, height: 80);
        using var expected = new TestConsole().Width(120);
        expected.Write(new FigletText(AppInfo.Name));
        var first = expected.Lines.Count;
        var last = Array.FindIndex(lines, first, line => line.StartsWith('╭'));

        Assert.True(last > first + 5);
        Assert.Equal(
            WithoutSpaces(Punchline.General + Punchline.Aspire + "Repository: " + RepositoryUrl + "Author: William Liebenberg" + "License: MIT"),
            WithoutSpaces(string.Concat(lines[first..last])));
        Assert.All(lines, line => Assert.True(new Segment(line).CellCount() <= width, line));

        static string WithoutSpaces(string text) => text.Replace(" ", "", StringComparison.Ordinal);
    }

    [Fact]
    public void Banner_uses_multiple_foreground_colors()
    {
        using var console = new TestConsole().Width(120).Colors(ColorSystem.TrueColor).EmitAnsiSequences();
        console.Write(DashboardView.Render(new MirrorOptions(), MirrorSnapshot.Empty, [], Now, console.Profile, Punchline));

        string[] expected = ["128;0;255", "153;21;240", "179;42;225", "204;63;210", "230;84;195", "255;105;180"];
        var banner = BannerRows(console);
        Assert.Equal(expected.Length, banner.Length);
        for (var row = 0; row < banner.Length; row++)
        {
            var colors = Regex.Matches(banner[row], @"\x1b\[38;2;(\d+;\d+;\d+);48;2;0;0;0m")
                .Select(match => match.Groups[1].Value).Distinct();
            Assert.Equal(expected[row], Assert.Single(colors));
        }
    }

    [Fact]
    public void Banner_uses_standard_foreground_colors_on_limited_color_terminals()
    {
        using var console = new TestConsole().Width(120).Colors(ColorSystem.Standard).EmitAnsiSequences();
        console.Write(DashboardView.Render(new MirrorOptions(), MirrorSnapshot.Empty, [], Now, console.Profile, Punchline));

        Assert.All(BannerRows(console), row =>
        {
            Assert.Matches(@"\x1b\[(?:3[0-7]|9[0-7]);40m", row);
            Assert.DoesNotContain("\x1b[38;", row, StringComparison.Ordinal);
        });
        Assert.DoesNotContain("48;2;", console.Output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, 0, 0, 0)]
    [InlineData(true, 12, 34, 56)]
    public void Every_dashboard_cell_has_a_background_independent_of_the_terminal_theme(bool custom, byte red, byte green, byte blue)
    {
        using var console = new TestConsole().Width(90).Height(30).Colors(ColorSystem.TrueColor).EmitAnsiSequences();
        var snapshot = new MirrorSnapshot(Endpoint, true, null, [Open(5432, "postgres")]);
        var theme = custom ? DashboardTheme.Default with { Background = new Color(red, green, blue) } : null;
        console.Write(DashboardView.Render(new MirrorOptions(), snapshot, [Line("Info")], Now, console.Profile, Punchline, theme));

        var rows = console.Lines.Where(line => line.Length > 0).ToArray();
        Assert.NotEmpty(rows);
        // Removing the background-colored runs and the resets should leave no dashboard cells that would
        // inherit the host's background, whether the host uses a light or a dark theme.
        var paintedRunOrReset = $@"\x1b\[(?:(?:38;2;\d+;\d+;\d+;)?48;2;{red};{green};{blue}m[^\x1b]*|0m)";
        Assert.All(rows, row => Assert.Empty(Regex.Replace(row, paintedRunOrReset, "")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Palette_roles_are_applied_to_their_dashboard_elements(bool custom)
    {
        var theme = custom ? new DashboardTheme
        {
            Background = new Color(34, 35, 36),
            ConnectionBorder = new Color(1, 2, 3),
            PortsBorder = new Color(4, 5, 6),
            LogBorder = new Color(7, 8, 9),
            Title = new Color(10, 11, 12),
            Content = new Color(13, 14, 15),
            Muted = new Color(16, 17, 18),
            Success = new Color(19, 20, 21),
            Warning = new Color(22, 23, 24),
            Error = new Color(25, 26, 27),
            FigletStart = new Color(28, 29, 30),
            FigletEnd = new Color(31, 32, 33),
        } : DashboardTheme.Default;
        using var console = new TestConsole().Width(120).Height(35).SupportsUnicode(true).Colors(ColorSystem.TrueColor).EmitAnsiSequences();
        var pending = Retrying(3001, "pending", "", 0) with { Reason = null, RetryAt = null };
        var snapshot = new MirrorSnapshot(Endpoint, true, null, [Open(3000, "api[blue]"), pending, Retrying(3002, "web", "Address in use", 4)]);
        LogLine[] log =
        [
            Line("info [red]"), Line("trace", LogLevel.Trace), Line("debug", LogLevel.Debug),
            Line("warning", LogLevel.Warning), Line("error", LogLevel.Error), Line("critical", LogLevel.Critical),
            Line("➕ opened", eventId: Log.TunnelOpenedId), Line("➖ closed", eventId: Log.TunnelClosedId),
            Line("! failed", LogLevel.Warning, Log.TunnelFailedId),
        ];
        console.Write(DashboardView.Render(new MirrorOptions(), snapshot, log, Now, console.Profile, Punchline, custom ? theme : null));

        var banner = BannerRows(console);
        Assert.StartsWith(AnsiStyle(theme.FigletStart, theme.Background), banner[0], StringComparison.Ordinal);
        Assert.StartsWith(AnsiStyle(theme.FigletEnd, theme.Background), banner[^1], StringComparison.Ordinal);
        AssertColor(theme.Content, Punchline.General);
        AssertColor(theme.Content, Punchline.Aspire);
        AssertColor(theme.Muted, "Repository: " + RepositoryUrl);
        AssertColor(theme.Muted, "Author: William Liebenberg");
        AssertColor(theme.Muted, "License: MIT");
        AssertPanel(AppInfo.Name, theme.ConnectionBorder);
        AssertPanel("Mirrored ports (3)", theme.PortsBorder);
        AssertPanel("Log", theme.LogBorder);
        AssertColor(theme.Content, "remote");
        AssertColor(theme.Content, "api[blue]");
        AssertColor(theme.Content, "info [red]");
        AssertColor(theme.Muted, "Context");
        AssertColor(theme.Muted, "Container");
        var time = Now.ToLocalTime().ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
        AssertColor(theme.Muted, time + "  trace");
        AssertColor(theme.Muted, time + "  debug");
        AssertColor(theme.Success, "● reachable");
        AssertColor(theme.Success, "● open");
        AssertColor(theme.Success, "➕ opened");
        AssertColor(theme.Warning, "✗ starting");
        AssertColor(theme.Warning, "WARNING: warning");
        AssertColor(theme.Warning, "➖ closed");
        AssertColor(theme.Error, "✗ retry in 4s");
        AssertColor(theme.Error, "❌ Address in use");
        AssertColor(theme.Error, "ERROR: error");
        AssertColor(theme.Error, "ERROR: critical");
        AssertColor(theme.Error, "! failed");

        console.Write(DashboardView.Render(new MirrorOptions(), MirrorSnapshot.Empty, [], Now, console.Profile, Punchline, theme));
        AssertColor(theme.Warning, "connecting…");
        console.Write(DashboardView.Render(new MirrorOptions(), snapshot with { DockerError = "Docker unavailable" }, [], Now, console.Profile, Punchline, theme));
        AssertColor(theme.Error, "✗ Docker unavailable");
        AssertPanel(AppInfo.Name, theme.Error);

        void AssertColor(Color color, string text) =>
            Assert.Contains(AnsiStyle(color, theme.Background) + text, console.Output, StringComparison.Ordinal);

        void AssertPanel(string title, Color border) => Assert.Contains(console.Lines, line =>
            line.StartsWith(AnsiStyle(border, theme.Background) + "╭", StringComparison.Ordinal)
            && line.Contains(AnsiStyle(theme.Title, theme.Background) + title, StringComparison.Ordinal));
    }

    private static string AnsiStyle(Color color) => AnsiStyle(color, DashboardTheme.Default.Background);

    private static string AnsiStyle(Color foreground, Color background) =>
        $"\x1b[38;2;{foreground.R};{foreground.G};{foreground.B};48;2;{background.R};{background.G};{background.B}m";

    private static string[] BannerRows(TestConsole console)
    {
        var lines = console.Lines.ToArray();
        var firstPunchlineRow = IndexOf(lines, Punchline.General);
        Assert.True(firstPunchlineRow > 0);
        return lines[..firstPunchlineRow];
    }

    [Theory]
    [InlineData(20, 5)]
    [InlineData(8, 3)]
    [InlineData(1, 1)]
    public void Narrow_short_terminal_renders_clipped_banner(int width, int height)
    {
        var lines = Render(new MirrorSnapshot(Endpoint, true, null, [Open(5432, "postgres")]), width: width, height: height);

        using var expected = new TestConsole().Width(120);
        expected.Write(new FigletText(AppInfo.Name));
        var clipped = expected.Lines.Select(line => line[..Math.Min(line.Length, width)].TrimEnd()).ToArray();
        Assert.Equal(clipped, lines[..clipped.Length]);
        Assert.All(lines, line => Assert.True(new Segment(line).CellCount() <= width, line));
    }

    [Fact]
    public void Header_shows_the_connection()
    {
        var lines = Render(new MirrorSnapshot(Endpoint, true, null, []));
        Assert.Contains(lines, line => line.Contains("Context  remote (ssh://me@dockerhost)", StringComparison.Ordinal) && line.Contains("SSH  me@dockerhost", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Contains("Bind  127.0.0.1", StringComparison.Ordinal) && line.Contains("● reachable", StringComparison.Ordinal) && line.Contains("Ctrl+C to stop", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Contains("Mirrored ports (0)", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Contains("No published TCP ports.", StringComparison.Ordinal));
    }

    [Fact]
    public void Before_the_first_poll_the_header_says_so()
    {
        var lines = Render(MirrorSnapshot.Empty);
        Assert.Contains(lines, line => line.Contains("Context  resolving…", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Contains("Docker  connecting…", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Contains("Waiting for Docker…", StringComparison.Ordinal));
    }

    [Fact]
    public void Ports_are_grouped_by_container_and_sorted()
    {
        var lines = Render(new MirrorSnapshot(Endpoint, true, null, [Open(9000, ""), Open(8443, "web"), Open(5432, "postgres"), Open(8080, "web"), Open(3000, "api")]));

        Assert.Contains(lines, line => line.Contains("Mirrored ports (5)", StringComparison.Ordinal));
        int[] order = [IndexOf(lines, "localhost:3000"), IndexOf(lines, "localhost:5432"), IndexOf(lines, "localhost:8080"), IndexOf(lines, "localhost:8443"), IndexOf(lines, "localhost:9000")];
        Assert.All(order, index => Assert.True(index >= 0));
        Assert.Equal(order.Order(), order);
        Assert.Matches(@"│ api\s+localhost:3000\s+127\.0\.0\.1:3000\s+● open", lines[order[0]]);
        Assert.Matches(@"│ web\s+localhost:8080", lines[order[2]]);
        Assert.Matches(@"│\s+localhost:8443", lines[order[3]]);
        Assert.Matches(@"│ -\s+localhost:9000", lines[order[4]]);
    }

    [Theory]
    [InlineData(4, "✗ retry in 4s")]
    [InlineData(3.2, "✗ retry in 4s")]
    [InlineData(-1, "✗ retrying")]
    public void Retrying_port_counts_down(double seconds, string expected)
    {
        var lines = Render(new MirrorSnapshot(Endpoint, true, null, [Retrying(3000, "api", "bind: Address already in use", seconds)]));

        Assert.Contains(lines, line => line.Contains(expected, StringComparison.Ordinal));
    }

    [Fact]
    public void Docker_error_is_shown_in_red()
    {
        const string error = "Unable to query Docker context 'remote'. Network is unreachable";
        using var console = new TestConsole().Width(120).Height(30).SupportsUnicode(true).Colors(ColorSystem.TrueColor).EmitAnsiSequences();

        console.Write(DashboardView.Render(new MirrorOptions(), new MirrorSnapshot(Endpoint, true, error, [Open(5432, "postgres")]), [], Now, console.Profile, Punchline));

        Assert.Contains(AnsiStyle(DashboardTheme.Default.Error) + "✗ " + error, console.Output, StringComparison.Ordinal);
        Assert.Contains("postgres", console.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("Ctrl+C", console.Output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(35)]
    [InlineData(79)]
    [InlineData(80)]
    [InlineData(91)]
    [InlineData(120)]
    public void Full_width_panels_stack_below_the_banner(int width)
    {
        var lines = Render(new MirrorSnapshot(Endpoint, true, null, []), width: width);

        var connection = ConnectionIndex(lines);
        var ports = IndexOf(lines, "Mirrored ports (0)");
        var log = IndexOf(lines, "╭─Log─");
        Assert.True(connection >= 0);
        Assert.Equal(connection + 4, ports);
        Assert.Equal(ports + 3, log);
        Assert.Contains("No published TCP ports.", lines[ports + 1], StringComparison.Ordinal);
        Assert.Contains("No messages yet.", lines[log + 1], StringComparison.Ordinal);

        Assert.All(lines[connection..(log + 3)], line => Assert.Equal(width, new Segment(line).CellCount()));
        Assert.All(new[] { connection, ports, log }, index => Assert.Matches(@"^╭[^╭╮]*╮$", lines[index]));
        Assert.All(new[] { ports - 1, log - 1, log + 2 }, index => Assert.Matches(@"^╰─+╯$", lines[index]));
        Assert.All(new[] { connection + 1, connection + 2, ports + 1, log + 1 }, index =>
            Assert.Matches(@"^│[^│]*│$", lines[index]));
    }

    [Theory]
    [InlineData(35, true, "✗ retry in 60s", "❌", "…")]
    [InlineData(35, false, "x retry in 60s", "x", "...")]
    [InlineData(20, true, "✗ 60s", "❌", "…")]
    [InlineData(20, false, "x 60s", "x", "...")]
    public void Compact_retry_rows_keep_the_container_and_put_the_reason_below(int width, bool unicode, string status, string icon, string ellipsis)
    {
        const string reason = "Address already in use on the local machine";
        var lines = Render(new MirrorSnapshot(Endpoint, true, null,
            [Retrying(65534, "web", reason, 60), Retrying(65535, "web", reason, 60)]), width: width, unicode: unicode);

        var first = IndexOf(lines, "65534");
        var second = IndexOf(lines, "65535");
        Assert.True(first >= 0);
        Assert.Equal(first + 2, second);
        Assert.Contains($"65534 web {status}", lines[first], StringComparison.Ordinal);
        Assert.Contains($"65535 {status}", lines[second], StringComparison.Ordinal);
        Assert.DoesNotContain("Address", lines[first], StringComparison.Ordinal);
        Assert.All(new[] { lines[first + 1], lines[second + 1] }, line =>
        {
            Assert.StartsWith($"{icon} Address", line.TrimStart('│', '|', ' '), StringComparison.Ordinal);
            Assert.Contains(ellipsis, line, StringComparison.Ordinal);
        });
        Assert.All(lines, line => Assert.True(new Segment(line).CellCount() <= width, line));
    }

    [Theory]
    [InlineData(80, true, "❌")]
    [InlineData(90, false, "x")]
    public void Bind_failure_cause_is_readable_on_the_line_below_the_port(int width, bool unicode, string icon)
    {
        const string reason = "bind [::1]:3000: Address already in use channel_setup_fwd_listener_tcpip: cannot listen to port: 3000";
        var log = new[] { Line($" ! localhost:3000 (api) failed: {reason} (retry in 4s)", eventId: Log.TunnelFailedId) };
        var lines = Render(new MirrorSnapshot(Endpoint, true, null, [Retrying(3000, "api", reason, 4)]), log, width: width, unicode: unicode);

        var status = IndexOf(lines, "retry in 4s");
        Assert.True(status >= 0);
        Assert.Contains("localhost:3000", lines[status], StringComparison.Ordinal);
        Assert.DoesNotContain("Address", lines[status], StringComparison.Ordinal);
        Assert.StartsWith($"{icon} Address already in use", lines[status + 1].TrimStart('│', '|', ' '), StringComparison.Ordinal);
        var logHeader = IndexOf(lines, "Log");
        Assert.Equal(status + 3, logHeader);
        Assert.Contains("! localhost:3000 (api) failed:", lines[logHeader + 1], StringComparison.Ordinal);
        Assert.Equal(23, lines.Length);
        Assert.All(lines, line => Assert.True(new Segment(line).CellCount() <= width, line));
    }

    [Theory]
    [InlineData(true, true, "wor… start", "✗ starting")]
    [InlineData(true, false, "w... start", "x starting")]
    [InlineData(false, true, "wor… retry", "✗ retrying")]
    [InlineData(false, false, "w... retry", "x retrying")]
    public void Compact_starting_and_due_retry_rows_keep_the_container_prefix(bool starting, bool unicode, string firstRow, string secondStatus)
    {
        var port = Retrying(65534, "worker", "Address already in use", 0) with { Reason = null };
        if (starting)
            port = port with { RetryAt = null };

        var lines = Render(new MirrorSnapshot(Endpoint, true, null, [port, port with { LocalPort = 65535 }]), width: 20, unicode: unicode);

        var first = IndexOf(lines, "65534");
        var second = IndexOf(lines, "65535");
        Assert.True(first >= 0);
        Assert.Equal(first + 1, second);
        Assert.Contains($"65534 {firstRow}", lines[first], StringComparison.Ordinal);
        Assert.Contains($"65535 {secondStatus}", lines[second], StringComparison.Ordinal);
    }

    [Fact]
    public void Log_keeps_the_newest_lines_that_fit()
    {
        var log = Enumerable.Range(0, 100).Select(i => Line($"message {i:00}")).ToArray();

        var lines = Render(new MirrorSnapshot(Endpoint, true, null, [Open(5432, "postgres")]), log, height: 27);

        // Banner (6) + project info (5) + connection (4) + ports (4) + log borders (2) + 5 log lines = 26.
        Assert.Equal(26, lines.Length);
        Assert.Equal(Enumerable.Range(95, 5).Select(i => $"message {i}"), Messages(lines));
    }

    [Fact]
    public void Wrapped_information_consumes_more_of_the_log_budget()
    {
        var log = Enumerable.Range(0, 100).Select(i => Line($"message {i:00}")).ToArray();
        const int height = 32;
        var wide = Render(MirrorSnapshot.Empty, log, width: 90, height: height);
        var narrow = Render(MirrorSnapshot.Empty, log, width: 35, height: height);

        var wrappedRows = ConnectionIndex(narrow) - ConnectionIndex(wide);
        Assert.True(wrappedRows > 0);
        Assert.Equal(height - 1, wide.Length);
        Assert.Equal(height - 1, narrow.Length);
        Assert.Equal(Messages(wide).Skip(wrappedRows), Messages(narrow));
    }

    [Theory]
    [InlineData(0, 4)]
    [InlineData(100, 2)]
    public void Ports_and_logs_share_the_available_height(int logCount, int visiblePorts)
    {
        var ports = Enumerable.Range(3000, 20).Reverse().Select(i => Open(i, "api")).ToArray();
        var log = Enumerable.Range(0, logCount).Select(i => Line($"message {i:00}")).ToArray();
        var lines = Render(new MirrorSnapshot(Endpoint, true, null, ports), log, height: 27);

        Assert.Equal(26, lines.Length);
        Assert.Equal(Enumerable.Range(3000, visiblePorts).Select(i => $"localhost:{i}"), lines.SelectMany(line => Regex.Matches(line, @"localhost:\d+").Select(match => match.Value)));
        var logHeader = IndexOf(lines, "╭─Log─");
        Assert.True(logHeader >= 2);
        Assert.Contains($"+{ports.Length - visiblePorts} more ports", lines[logHeader - 2], StringComparison.Ordinal);
        Assert.Equal(logCount == 0 ? [] : Enumerable.Range(97, 3).Select(i => $"message {i}"), Messages(lines));
    }

    [Fact]
    public void Failure_details_count_toward_the_port_budget_without_displacing_recent_logs()
    {
        var ports = Enumerable.Range(3000, 20).Reverse().Select(i => Retrying(i, "api", $"failure {i}", 4)).ToArray();
        var log = Enumerable.Range(0, 100).Select(i => Line($"message {i:00}")).ToArray();

        var lines = Render(new MirrorSnapshot(Endpoint, true, null, ports), log, height: 28);

        Assert.Equal(27, lines.Length);
        Assert.Contains(lines, line => line.Contains("Mirrored ports (20)", StringComparison.Ordinal));
        Assert.Equal(Enumerable.Range(3000, 2).Select(i => $"localhost:{i}"), lines.SelectMany(line => Regex.Matches(line, @"localhost:\d+").Select(match => match.Value)));
        Assert.Equal("failure 3000", Assert.Single(lines.SelectMany(line => Regex.Matches(line, @"failure \d+").Select(match => match.Value))));
        Assert.Contains(lines, line => line.Contains("+18 more ports", StringComparison.Ordinal));
        Assert.Equal(Enumerable.Range(97, 3).Select(i => $"message {i}"), Messages(lines));
    }

    [Fact]
    public void Stacked_panel_keeps_the_retry_summary_when_the_detail_would_crowd_out_logs()
    {
        var log = Enumerable.Range(0, 10).Select(i => Line($"message {i}")).ToArray();

        var lines = Render(new MirrorSnapshot(Endpoint, true, null, [Retrying(3000, "api", "Address already in use", 4)]), log, width: 79, height: 25);

        Assert.Equal(24, lines.Length);
        Assert.Contains(lines, line => line.Contains("retry in 4s", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, line => line.Contains("Address already in use", StringComparison.Ordinal));
        Assert.Equal(Enumerable.Range(7, 3).Select(i => $"message {i}"), Messages(lines));
    }

    private static IEnumerable<string> Messages(string[] lines) =>
        lines.SelectMany(line => Regex.Matches(line, @"message \d+").Select(match => match.Value));

    [Theory]
    [InlineData(79)]
    [InlineData(90)]
    public void Short_terminal_keeps_the_newest_log_lines_in_the_rendered_frame(int width)
    {
        var log = Enumerable.Range(0, 10).Select(i => Line($"message {i}")).ToArray();

        var lines = Render(new MirrorSnapshot(Endpoint, true, null, [Open(5432, "postgres")]), log, width: width, height: 8);

        Assert.Equal(Enumerable.Range(log.Length - DashboardView.MinimumLogLines, DashboardView.MinimumLogLines).Select(i => $"message {i}"), Messages(lines));
    }

    [Fact]
    public void Log_lines_preserve_symbols_and_follow_the_console_prefixes()
    {
        var time = Now.ToLocalTime().ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
        var lines = Render(
            new MirrorSnapshot(Endpoint, true, null, []),
            [
                Line(" ➕ localhost:5432 ➡️ mac+alias ➡️ 127.0.0.1:5432 (db-*)", eventId: Log.TunnelOpenedId),
                Line(" ➖ localhost:5432 (db-*)", eventId: Log.TunnelClosedId),
                Line("Docker diagnostic: * -> + -", LogLevel.Warning, 200),
                Line("broken", LogLevel.Error, 300),
                new LogLine(Now, LogLevel.Error, 300, "   at Somewhere()", IsContinuation: true),
            ], width: 220);

        Assert.Contains(lines, line => line.Contains($"│ {time}  ➕ localhost:5432", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Contains($"│ {time}  ➖ localhost:5432", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Contains($"│ {time}  WARNING: Docker diagnostic:", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Contains($"│ {time}  ERROR: broken", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Contains("│ " + new string(' ', 10) + "   at Somewhere()", StringComparison.Ordinal));
    }

    [Fact]
    public void Tunnel_log_colours_follow_event_ids()
    {
        using var console = new TestConsole().Width(90).Height(30).Colors(ColorSystem.TrueColor).EmitAnsiSequences();
        LogLine[] log =
        [
            Line(" ➕ opened", eventId: Log.TunnelOpenedId),
            Line(" ➖ closed", eventId: Log.TunnelClosedId),
            Line(" ! failed", LogLevel.Warning, Log.TunnelFailedId),
        ];
        console.Write(DashboardView.Render(new MirrorOptions(), MirrorSnapshot.Empty, log, Now, console.Profile, Punchline));

        Assert.Contains(AnsiStyle(DashboardTheme.Default.Success) + "➕ opened", console.Output, StringComparison.Ordinal);
        Assert.Contains(AnsiStyle(DashboardTheme.Default.Warning) + "➖ closed", console.Output, StringComparison.Ordinal);
        Assert.Contains(AnsiStyle(DashboardTheme.Default.Error) + "! failed", console.Output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(21, "➕ a …")]
    [InlineData(22, "➕ a ➡️…")]
    public void Narrow_log_clips_whole_emoji_without_wrapping(int width, string expected)
    {
        var lines = Render(MirrorSnapshot.Empty, [Line(" ➕ a ➡️ tail", eventId: Log.TunnelOpenedId)], width: width);
        var row = Assert.Single(lines, line => line.Contains('➕'));

        Assert.Contains(expected, row, StringComparison.Ordinal);
        Assert.DoesNotContain(lines, line => line.Contains("tail", StringComparison.Ordinal));
        Assert.All(lines, line => Assert.True(new Segment(line).CellCount() <= width, line));
    }

    [Theory]
    [InlineData(true, "…", "✗")]
    [InlineData(false, "...", "x")]
    public void Long_lines_are_cut_to_their_panel_width(bool unicode, string ellipsis, string failed)
    {
        var port = Retrying(65535, "frontend-with-a-long-container-name", "Address already in use\n" + new string('a', 100), 4) with
        {
            Remote = "[2001:db8:85a3:0000:0000:8a2e:0370:7334]:65535",
        };
        var lines = Render(
            new MirrorSnapshot(Endpoint, true, null, [port]),
            [Line("bind " + new string('a', 100) + "\nshould not be a new row", LogLevel.Warning, 200)],
            width: 80, unicode: unicode);

        Assert.Equal(23, lines.Length);
        Assert.All(lines, line => Assert.True(new Segment(line).CellCount() <= 80, line));
        var portsIndex = IndexOf(lines, "localhost:65535");
        Assert.Contains(failed + " retry in 4s", lines[portsIndex], StringComparison.Ordinal);
        Assert.Contains(ellipsis, lines[portsIndex], StringComparison.Ordinal);
        Assert.Contains("Address already in use", lines[portsIndex + 1], StringComparison.Ordinal);
        Assert.Contains(ellipsis, lines[portsIndex + 1], StringComparison.Ordinal);
        var logIndex = IndexOf(lines, "Log");
        Assert.Equal(logIndex + 1, IndexOf(lines, "WARNING: bind"));
        Assert.Contains(ellipsis, lines[logIndex + 1], StringComparison.Ordinal);
        Assert.DoesNotContain(lines, line => line.Contains("should not be a new row", StringComparison.Ordinal));
    }

    [Fact]
    public void Wide_unicode_text_fits_in_its_panel_without_wrapping()
    {
        var text = string.Concat(Enumerable.Repeat("港\uD83D\uDEA2", 40));
        var lines = Render(new MirrorSnapshot(Endpoint, true, null, [Open(5432, text)]), [Line(text)], width: 80);

        Assert.Equal(22, lines.Length);
        Assert.All(lines, line => Assert.True(new Segment(line).CellCount() <= 80, line));
        Assert.Equal(1, lines.Count(line => line.Contains("localhost:5432", StringComparison.Ordinal)));
        Assert.Equal(2, lines.Count(line => line.Contains('港') && line.Contains('…')));
    }

    [Fact]
    public void Non_unicode_profile_uses_green_circle_for_healthy_status()
    {
        var lines = Render(new MirrorSnapshot(Endpoint, true, null, [Open(5432, "postgres"), Retrying(3000, "api", "in use", 2)]), unicode: false);

        Assert.Contains(lines, line => line.Contains("🟢 open", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Contains("x retry in 2s", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Contains("x in use", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Contains("🟢 reachable", StringComparison.Ordinal));
    }

    [Fact]
    public void Non_unicode_profile_keeps_ascii_ellipsis()
    {
        var lines = Render(MirrorSnapshot.Empty, unicode: false);
        Assert.Contains(lines, line => line.Contains("Docker  connecting...", StringComparison.Ordinal));
    }
}
