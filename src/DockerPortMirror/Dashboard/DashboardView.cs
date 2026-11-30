using System.Globalization;
using System.Text;
using DockerPortMirror.Cli;
using DockerPortMirror.Diagnostics;
using DockerPortMirror.Mirroring;
using Microsoft.Extensions.Logging;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace DockerPortMirror.Dashboard;

/// <summary>
/// Draws the banner, project information and connection details above full-width panels for mirrored ports
/// and recent logs, stacked in that order.
/// </summary>
internal sealed class DashboardView(DashboardTheme theme, int width)
{
    /// <summary>The rendered view keeps at least this many log lines when available, even if the live frame is cropped.</summary>
    public const int MinimumLogLines = 3;

    private const int MinimumWidth = 20;
    private const int PanelWidthOverhead = 4; // Borders and horizontal padding.
    private const int PanelHeightOverhead = 2; // Top and bottom borders.
    private const int MaximumContainerWidth = 24;
    private const int ColumnGap = 1;
    private const string Gap = "    ";

    private static readonly Symbols UnicodeSymbols = new("●", "✗", "❌", "…");
    private static readonly Symbols FallbackSymbols = new("\U0001F7E2", "x", "x", "...");

    public static IRenderable Render(MirrorOptions options, MirrorSnapshot snapshot, IReadOnlyList<LogLine> log, DateTimeOffset now, Profile profile, DashboardPunchline punchline, DashboardTheme? theme = null)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return new DashboardView(theme ?? DashboardTheme.Default, profile.Width)
            .RenderFrame(options, snapshot, log, now, profile, punchline);
    }

    private DashboardSurface RenderFrame(MirrorOptions options, MirrorSnapshot snapshot, IReadOnlyList<LogLine> log, DateTimeOffset now, Profile profile, DashboardPunchline punchline)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(log);

        var symbols = profile.Capabilities.Unicode ? UnicodeSymbols : FallbackSymbols;
        var inner = Math.Max(width, MinimumWidth) - PanelWidthOverhead;
        var banner = new GradientBanner(theme);
        var projectInfo = ProjectInfo(punchline);
        var header = Header(options, snapshot, inner, symbols);

        // One line stays free when possible, so the live region never scrolls the terminal.
        var renderOptions = new RenderOptions(profile.Capabilities, new Size(width, profile.Height));
        var available = profile.Height - 1 - HeightOf(banner, renderOptions, width)
            - HeightOf(projectInfo, renderOptions, width) - HeightOf(header, renderOptions, width);
        var reservedLogLines = Math.Clamp(log.Count, 1, MinimumLogLines);
        var portsLines = Math.Max(1, available - 2 * PanelHeightOverhead - reservedLogLines);
        var ports = Ports(snapshot, now, portsLines, inner, symbols);
        var logLines = Math.Max(MinimumLogLines, available - HeightOf(ports, renderOptions, width) - PanelHeightOverhead);
        return new DashboardSurface(new Rows(banner, projectInfo, header, ports, Log(log, logLines, inner, symbols)), theme.Background);
    }

    private Rows ProjectInfo(DashboardPunchline punchline) => new(
        WrappedText(punchline.General, theme.Content),
        WrappedText(punchline.Aspire, theme.Content),
        WrappedText("Repository: https://github.com/william-liebenberg/DockerPortMirror", theme.Muted),
        WrappedText("Author: William Liebenberg", theme.Muted),
        WrappedText("License: MIT", theme.Muted));

    private static Text WrappedText(string text, Color color) => new(text, new Style(color)) { Overflow = Overflow.Fold };

    private Panel Header(MirrorOptions options, MirrorSnapshot snapshot, int width, Symbols symbols)
    {
        Part[] first = snapshot.Endpoint is { } endpoint
            ?
            [
                Label("Context  "), new(endpoint.Context), new($" ({endpoint.Host})", theme.Muted, Flexible: true),
                Label(Gap + "SSH  "), new(endpoint.SshTarget.Destination),
            ]
            : [Label("Context  "), new("resolving" + symbols.Ellipsis, theme.Warning)];

        Part docker = snapshot.DockerError is { } error
            ? new($"{symbols.Failed} {OneLine(error.Trim())}", theme.Error, Flexible: true)
            : snapshot.HasPolled
                ? new($"{symbols.Ok} reachable", theme.Success)
                : new("connecting" + symbols.Ellipsis, theme.Warning);
        Part[] second =
        [
            Label("Bind  "), new(options.BindAddress),
            Label(Gap + "Poll  "), new(options.PollSeconds.ToString(CultureInfo.InvariantCulture) + "s"),
            Label(Gap + "Docker  "), docker,

            // While Docker is down, its error needs the room more than the hint.
            Label(snapshot.DockerError is null ? Gap + "Ctrl+C to stop" : ""),
        ];

        return Panel(new Rows(Line(first, width, symbols), Line(second, width, symbols)),
            $" {AppInfo.Name} {AppInfo.Version} ", snapshot.DockerError is null ? theme.ConnectionBorder : theme.Error);
    }

    private Panel Ports(MirrorSnapshot snapshot, DateTimeOffset now, int height, int width, Symbols symbols)
    {
        IRenderable body = snapshot.Ports.Count == 0
            ? Line([new(snapshot.HasPolled ? "No published TCP ports." : "Waiting for Docker" + symbols.Ellipsis, snapshot.HasPolled ? theme.Muted : theme.Warning)], width, symbols)
            : PortTable(snapshot.Ports, now, height, width, symbols);

        return Panel(body, $" Mirrored ports ({snapshot.Ports.Count}) ", theme.PortsBorder);
    }

    private Panel Panel(IRenderable body, string title, Color border) => new(body)
    {
        Header = new PanelHeader(Foreground(Markup.Escape(title.Trim()), theme.Title)),
        // Even an empty rounded panel needs two cells for its corners.
        Border = width < 2 ? BoxBorder.None : BoxBorder.Rounded,
        Padding = width < 2 ? new Padding(0, 0) : new Padding(1, 0),
        BorderStyle = new Style(border),
        Expand = true,
    };

    private Rows PortTable(IReadOnlyList<PortStatus> ports, DateTimeOffset now, int height, int width, Symbols symbols)
    {
        // A compact row keeps the port number and state readable when four columns would not fit.
        var compact = width < 36;
        var remaining = height - (compact ? 0 : 1);
        var visible = new List<PortRow>();

        // Sorted by container then port, with unnamed ports last, so the ports of one container read together.
        var sorted = ports
            .OrderBy(port => port.Container.Length == 0)
            .ThenBy(port => port.Container, StringComparer.OrdinalIgnoreCase)
            .ThenBy(port => port.LocalPort);
        foreach (var port in sorted)
        {
            // Reserve an omission line when more ports follow. If only the summary fits, keep it without its detail.
            var reserved = visible.Count + 1 < ports.Count ? 1 : 0;
            if (remaining <= reserved)
                break;

            remaining--;
            var detail = remaining > reserved ? FailureReason(port) : null;
            if (detail is not null)
                remaining--;
            visible.Add(new PortRow(port, ContainerName(port), $"localhost:{port.LocalPort}", OneLine(port.Remote), detail));
        }

        var lines = new List<IRenderable>();
        if (visible.Count > 0)
        {
            var containerWidth = 0;
            var localWidth = 0;
            var remoteWidth = 0;
            var statusWidth = 0;
            if (!compact)
            {
                containerWidth = Math.Min(MaximumContainerWidth, ColumnWidth("Container", visible.Select(row => row.Container)));
                localWidth = ColumnWidth("Local", visible.Select(row => row.Local));
                remoteWidth = ColumnWidth("Remote", visible.Select(row => row.Remote));
                var available = width - 3 * ColumnGap;
                // Reserve room for the retry countdown before allocating space to long addresses and names.
                var statusReserve = visible.Any(row => row.Port.State != PortState.Open) ? 17 : 6;
                var excess = Math.Max(0, containerWidth + localWidth + remoteWidth + statusReserve - available);
                ReduceWidth(ref containerWidth, 5, ref excess);
                ReduceWidth(ref remoteWidth, 5, ref excess);
                ReduceWidth(ref localWidth, 5, ref excess);
                statusWidth = available - containerWidth - localWidth - remoteWidth;
                lines.Add(Columns("Container", "Local", "Remote", "Status", theme.Muted, theme.Muted, header: true));
            }

            string? previous = null;
            foreach (var row in visible)
            {
                // The container name is shown once per group.
                var container = string.Equals(row.Port.Container, previous, StringComparison.Ordinal) ? "" : row.Container;
                previous = row.Port.Container;
                lines.Add(compact
                    ? CompactPortLine(row.Port, container, now, width, symbols)
                    : Columns(container, row.Local, row.Remote, StatusText(row.Port, now, symbols, statusWidth),
                        row.Container == "-" ? theme.Muted : null, StatusColor(row.Port)));
                if (row.Detail is { } detail)
                    lines.Add(Line([new($"{symbols.FailureDetail} {detail}", theme.Error)], width, symbols));
            }

            // Compose the summary columns separately so details can use the full panel width.
            Markup Columns(string container, string local, string remote, string status, Color? containerColor, Color statusColor, bool header = false) =>
                Line([
                    new(PaddedColumn(container, containerWidth, symbols), containerColor),
                    new(PaddedColumn(local, localWidth, symbols), header ? theme.Muted : null),
                    new(PaddedColumn(remote, remoteWidth, symbols), header ? theme.Muted : null),
                    new(status, statusColor),
                ], width, symbols);
        }

        if (visible.Count < ports.Count)
            lines.Add(Line([new($"+{ports.Count - visible.Count} more ports", theme.Muted)], width, symbols));
        return new Rows(lines);
    }

    private Markup CompactPortLine(PortStatus port, string name, DateTimeOffset now, int width, Symbols symbols)
    {
        var local = port.LocalPort.ToString(CultureInfo.InvariantCulture) + " ";
        var available = width - local.Length;
        // Reserve a short name prefix and use a shorter state or countdown if the full label would crowd it out.
        var nameReserve = name.Length == 0 ? 0 : 1 + Math.Min(4, CellWidth(name));
        var status = StatusText(port, now, symbols, available - nameReserve);
        var remaining = available - CellWidth(status);
        if (name.Length > 0)
        {
            var nameWidth = CellWidth(name);
            Shorten(ref name, ref nameWidth, Math.Max(0, remaining - 1), symbols);
            if (name.Length > 0)
                name += " ";
        }

        return Line([new(local), new(name, port.Container.Length == 0 ? theme.Muted : null), new(status, StatusColor(port))], width, symbols);
    }

    private static string ContainerName(PortStatus port) => port.Container.Length == 0 ? "-" : OneLine(port.Container);

    private Color StatusColor(PortStatus port) => port.State == PortState.Open ? theme.Success
        : port.RetryAt is null && string.IsNullOrWhiteSpace(port.Reason) ? theme.Warning : theme.Error;

    private static int ColumnWidth(string header, IEnumerable<string> values) => Math.Max(header.Length, values.Max(CellWidth));

    private static void ReduceWidth(ref int width, int minimum, ref int excess)
    {
        var removed = Math.Min(width - minimum, excess);
        width -= removed;
        excess -= removed;
    }

    private static string PaddedColumn(string text, int width, Symbols symbols)
    {
        var textWidth = CellWidth(text);
        Shorten(ref text, ref textWidth, width, symbols);
        return text + new string(' ', width - CellWidth(text) + ColumnGap);
    }

    private static string StatusText(PortStatus port, DateTimeOffset now, Symbols symbols, int width = int.MaxValue)
    {
        if (port.State == PortState.Open)
            return $"{symbols.Ok} open";

        if (port.RetryAt is not { } retryAt)
            return FitStatus($"{symbols.Failed} starting", "start");

        var seconds = Math.Max(0, (int)Math.Ceiling((retryAt - now).TotalSeconds));
        if (seconds == 0)
            return FitStatus($"{symbols.Failed} retrying", "retry");

        var countdown = seconds.ToString(CultureInfo.InvariantCulture) + "s";
        return FitStatus($"{symbols.Failed} retry in {countdown}", $"{symbols.Failed} {countdown}");

        string FitStatus(string full, string compact) => CellWidth(full) <= width ? full : compact;
    }

    private static string? FailureReason(PortStatus port)
    {
        if (port.State == PortState.Open || string.IsNullOrWhiteSpace(port.Reason))
            return null;

        var reason = OneLine(port.Reason.Trim());
        // OpenSSH puts the bind address first; show the cause first so it survives truncation.
        var separator = reason.StartsWith("bind ", StringComparison.Ordinal) ? reason.IndexOf(": ", StringComparison.Ordinal) : -1;
        return separator > 0 ? $"{reason[(separator + 2)..]} ({reason[..separator]})" : reason;
    }

    private Panel Log(IReadOnlyList<LogLine> log, int height, int width, Symbols symbols)
    {
        var lines = log.Skip(Math.Max(0, log.Count - height)).Select(line => LogRow(line, width, symbols)).ToList();
        if (lines.Count == 0)
            lines.Add(Line([new("No messages yet.", theme.Muted)], width, symbols));

        return Panel(new Rows(lines), " Log ", theme.LogBorder);
    }

    private Markup LogRow(LogLine line, int width, Symbols symbols)
    {
        // Semantic roles and prefixes follow the plain console output (MirrorConsoleFormatter).
        var (prefix, color) = line.EventId switch
        {
            Diagnostics.Log.TunnelOpenedId => ("", theme.Success),
            Diagnostics.Log.TunnelClosedId => ("", theme.Warning),
            Diagnostics.Log.TunnelFailedId => ("", theme.Error),
            _ => line.Level switch
            {
                LogLevel.Trace or LogLevel.Debug => ("", theme.Muted),
                LogLevel.Warning => ("WARNING: ", theme.Warning),
                LogLevel.Error or LogLevel.Critical => ("ERROR: ", theme.Error),
                _ => ("", theme.Content),
            },
        };

        var time = line.IsContinuation ? "" : line.Time.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        var text = line.IsContinuation ? OneLine(line.Text) : prefix + OneLine(line.Text).TrimStart();
        return Line([new(time.PadRight(10), theme.Muted), new(text, color, Flexible: true)], width, symbols);
    }

    /// <summary>
    /// Builds one line of markup no wider than <paramref name="width"/>: flexible parts are shortened first, then
    /// whatever is at the end, with an ellipsis where text is cut.
    /// </summary>
    private Markup Line(IReadOnlyList<Part> parts, int width, Symbols symbols)
    {
        var texts = parts.Select(part => OneLine(part.Text)).ToArray();
        var widths = texts.Select(CellWidth).ToArray();
        var overflow = widths.Sum() - width;
        for (var i = 0; i < texts.Length && overflow > 0; i++)
        {
            if (parts[i].Flexible)
                overflow -= Shorten(ref texts[i], ref widths[i], Math.Max(1 + CellWidth(symbols.Ellipsis), widths[i] - overflow), symbols);
        }

        for (var i = texts.Length - 1; i >= 0 && overflow > 0; i--)
            overflow -= Shorten(ref texts[i], ref widths[i], Math.Max(0, widths[i] - overflow), symbols);

        var markup = new StringBuilder();
        for (var i = 0; i < texts.Length; i++)
        {
            if (texts[i].Length == 0)
                continue;
            var escaped = Markup.Escape(texts[i]);
            markup.Append(parts[i].Color is { } color ? Foreground(escaped, color) : escaped);
        }

        return new Markup(markup.ToString(), new Style(theme.Content));
    }

    private static string Foreground(string escaped, Color color) =>
        $"[#{color.R:X2}{color.G:X2}{color.B:X2}]{escaped}[/]";

    private static int CellWidth(string text) => new Segment(text).CellCount();

    /// <summary>Clips to the cell limit at a grapheme boundary and returns the number of cells removed.</summary>
    private static int Shorten(ref string text, ref int width, int limit, Symbols symbols)
    {
        if (width <= limit)
            return 0;

        var ellipsisWidth = CellWidth(symbols.Ellipsis);
        var suffix = limit > ellipsisWidth ? symbols.Ellipsis : "";
        var remaining = limit - (suffix.Length == 0 ? 0 : ellipsisWidth);
        var end = 0;
        while (end < text.Length && remaining > 0)
        {
            var length = StringInfo.GetNextTextElementLength(text.AsSpan(end));
            var cells = CellWidth(text.Substring(end, length));
            if (cells > remaining)
                break;
            end += length;
            remaining -= cells;
        }

        var before = width;
        text = text[..end] + suffix;
        width = CellWidth(text);
        return before - width;
    }

    /// <summary>The text on one line: line breaks, tabs and other control characters become spaces.</summary>
    private static string OneLine(string text)
    {
        if (!text.Any(c => char.IsControl(c) || c is '\u2028' or '\u2029'))
            return text;

        var builder = new StringBuilder(text.Length);
        foreach (var c in text)
            builder.Append(char.IsControl(c) || c is '\u2028' or '\u2029' ? ' ' : c);
        return builder.ToString();
    }

    private static int HeightOf(IRenderable renderable, RenderOptions options, int width) =>
        Segment.SplitLines(renderable.Render(options, width)).Count;

    private Part Label(string text) => new(text, theme.Muted);

    private readonly record struct Part(string Text, Color? Color = null, bool Flexible = false);

    private sealed record PortRow(PortStatus Port, string Container, string Local, string Remote, string? Detail);

    private sealed record Symbols(string Ok, string Failed, string FailureDetail, string Ellipsis);
}
