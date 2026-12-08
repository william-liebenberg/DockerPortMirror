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
    private const int MinimumPortTableWidth = 36;
    private const int PanelWidthOverhead = 4; // Borders and horizontal padding.
    private const int PanelHeightOverhead = 2; // Top and bottom borders.
    private const int MaximumContainerWidth = 24;
    private const int ColumnGap = 1;
    private const string Gap = "    ";
    private const string Author = "Author: William Liebenberg";
    private const string License = "License: MIT";
    private const string CompactAttribution = Author + Gap + License;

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
        var projectInfoHeight = HeightOf(projectInfo, renderOptions, width);
        var available = profile.Height - 1 - HeightOf(banner, renderOptions, width)
            - projectInfoHeight - HeightOf(header, renderOptions, width);
        var reservedLogLines = Math.Clamp(log.Count, 1, MinimumLogLines);
        var reservedRows = 2 * PanelHeightOverhead + reservedLogLines;

        // Reclaim a row for ports when necessary without shortening the punchlines or dropping any metadata.
        if (snapshot.Ports.Count > 0 && available - reservedRows < MinimumPortTableHeight(snapshot.Ports.Count)
            && width >= CellWidth(CompactAttribution))
        {
            projectInfo = ProjectInfo(punchline, compact: true);
            available += projectInfoHeight - HeightOf(projectInfo, renderOptions, width);
        }

        var portsLines = Math.Max(1, available - reservedRows);
        var hasSpareLine = available - reservedRows >= 1;
        var ports = Ports(snapshot, now, portsLines, inner, symbols, hasSpareLine);
        var logLines = Math.Max(MinimumLogLines, available - HeightOf(ports, renderOptions, width) - PanelHeightOverhead);
        return new DashboardSurface(new Rows(banner, projectInfo, header, ports, Log(log, logLines, inner, symbols)), theme.Background);
    }

    private Rows ProjectInfo(DashboardPunchline punchline, bool compact = false)
    {
        var general = WrappedText(punchline.General, theme.Content);
        var aspire = WrappedText(punchline.Aspire, theme.Content);
        var repository = WrappedText("Repository: https://github.com/william-liebenberg/DockerPortMirror", theme.Muted);
        return compact
            ? new Rows(general, aspire, repository, WrappedText(CompactAttribution, theme.Muted))
            : new Rows(general, aspire, repository, WrappedText(Author, theme.Muted), WrappedText(License, theme.Muted));
    }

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

    private Panel Ports(MirrorSnapshot snapshot, DateTimeOffset now, int height, int width, Symbols symbols, bool hasSpareLine)
    {
        IRenderable body = snapshot.Ports.Count == 0
            ? Line([new(snapshot.HasPolled ? "No published TCP ports." : "Waiting for Docker" + symbols.Ellipsis, snapshot.HasPolled ? theme.Muted : theme.Warning)], width, symbols)
            : PortTable(snapshot.Ports, now, height, width, symbols, hasSpareLine);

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

    // A table needs a header, a port summary, and an omission line if there are undisplayed ports.
    private static int MinimumPortTableHeight(int portCount) => portCount > 1 ? 3 : 2;

    private Rows PortTable(IReadOnlyList<PortStatus> ports, DateTimeOffset now, int height, int width, Symbols symbols, bool hasSpareLine, bool forceCompact = false)
    {
        // Skip the column headings if they would leave no room for a port summary.
        var compact = forceCompact || width < MinimumPortTableWidth || height < MinimumPortTableHeight(ports.Count);
        var remaining = height - (compact ? 0 : 1);
        var visible = new List<PortRow>();

        // Sorted by container then port, with unnamed ports last, so the ports of one container read together.
        var sorted = ports
            .OrderBy(port => port.Container.Length == 0)
            .ThenBy(port => port.Container, StringComparer.OrdinalIgnoreCase)
            .ThenBy(port => port.LocalPort);
        foreach (var port in sorted)
        {
            // With just one row, prefer a real port to the omission line: the panel title already shows the total.
            var reserved = height > 1 && visible.Count + 1 < ports.Count ? 1 : 0;
            if (remaining <= reserved)
                break;

            var remote = OneLine(port.Remote);
            // Remote endpoints are numeric ASCII. Budget each folded line before adding failure details.
            var remoteLines = (remote.Length + width - 1) / width;
            var showRemote = compact && port.MappedRemotePort is not null && remoteLines < remaining - reserved;
            var pair = compact && !showRemote && port.MappedRemotePort is { } remotePort
                ? FormattableString.Invariant($"{port.LocalPort}>{remotePort}") : null;
            string? stackedStatus = null;
            if (pair is not null && port.State != PortState.Open)
            {
                var statusWidth = width - pair.Length - 1;
                if (CellWidth(StatusText(port, now, symbols, statusWidth, preferMarkedRetry: true)) > statusWidth)
                {
                    // Borrow the frame's spare line only for the first summary, and give hidden ports priority.
                    if (remaining - reserved < 2 && visible.Count == 0 && hasSpareLine)
                    {
                        height++;
                        remaining++;
                        reserved = ports.Count > 1 ? 1 : 0;
                    }

                    if (remaining - reserved >= 2)
                        stackedStatus = StatusText(port, now, symbols, width);
                    else if (visible.Count > 0)
                        break;
                }
            }

            remaining -= stackedStatus is null ? 1 : 2;
            if (showRemote)
                remaining -= remoteLines;
            var detail = remaining > reserved ? FailureReason(port) : null;
            if (detail is not null)
                remaining--;
            visible.Add(new PortRow(port, ContainerName(port), $"localhost:{port.LocalPort}", remote, showRemote, pair, stackedStatus, detail));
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
                var mapped = visible.Where(row => row.Port.MappedRemotePort is not null).ToArray();
                var minimumLocal = mapped.Length == 0 ? 5 : mapped.Max(row => CellWidth(row.Local));
                var minimumRemote = mapped.Length == 0 ? 5 : Math.Max(5, mapped.Max(row => CellWidth(row.Remote)));
                // Reserve room for the retry countdown before allocating space to long addresses and names.
                var statusReserve = visible.Any(row => row.Port.State != PortState.Open) ? 17
                    : mapped.Length == 0 ? 6 : CellWidth($"{symbols.Ok} open");
                var excess = Math.Max(0, containerWidth + localWidth + remoteWidth + statusReserve - available);
                ReduceWidth(ref containerWidth, 5, ref excess);
                ReduceWidth(ref remoteWidth, minimumRemote, ref excess);
                ReduceWidth(ref localWidth, minimumLocal, ref excess);
                // If a mapped endpoint would have to be clipped, lay out the rows again with room for stacked endpoints.
                if (mapped.Length > 0 && excess > 0)
                    return PortTable(ports, now, height, width, symbols, hasSpareLine, forceCompact: true);

                statusWidth = available - containerWidth - localWidth - remoteWidth;
                lines.Add(Columns("Container", "Local", "Remote", "Status", theme.Muted, theme.Muted, header: true));
            }

            string? previous = null;
            foreach (var row in visible)
            {
                // The container name is shown once per group.
                var container = string.Equals(row.Port.Container, previous, StringComparison.Ordinal) ? "" : row.Container;
                previous = row.Port.Container;
                if (row.StackedStatus is { } status)
                {
                    lines.Add(Line([new(row.Pair!), new(container.Length == 0 ? "" : " " + container, row.Container == "-" ? theme.Muted : null)], width, symbols));
                    lines.Add(Line([new(status, StatusColor(row.Port))], width, symbols));
                }
                else
                {
                    lines.Add(compact
                        ? CompactPortLine(row, container, now, width, symbols)
                        : Columns(container, row.Local, row.Remote, StatusText(row.Port, now, symbols, statusWidth),
                            row.Container == "-" ? theme.Muted : null, StatusColor(row.Port)));
                }
                if (row.ShowRemote)
                    lines.Add(WrappedText(row.Remote, theme.Muted));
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

        if (visible.Count < ports.Count && remaining > 0)
            lines.Add(Line([new($"+{ports.Count - visible.Count} more ports", theme.Muted)], width, symbols));
        return new Rows(lines);
    }

    private Markup CompactPortLine(PortRow row, string name, DateTimeOffset now, int width, Symbols symbols)
    {
        var port = row.Port;
        var local = (row.Pair ?? (width >= MinimumPortTableWidth ? row.Local : port.LocalPort.ToString(CultureInfo.InvariantCulture))) + " ";
        var available = width - local.Length;
        // With a port pair, prioritize the state over the name if only the short summary fits.
        var nameReserve = row.Pair is not null || name.Length == 0 ? 0 : 1 + Math.Min(4, CellWidth(name));
        var status = StatusText(port, now, symbols, available - nameReserve, preferMarkedRetry: row.Pair is not null, squeezeRetry: row.Pair is not null);
        if (row.Pair is not null && port.State == PortState.Open && CellWidth(status) > available)
            status = "open";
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

    private static string StatusText(PortStatus port, DateTimeOffset now, Symbols symbols, int width = int.MaxValue, bool preferMarkedRetry = false, bool squeezeRetry = false)
    {
        if (port.State == PortState.Open)
            return $"{symbols.Ok} open";

        if (port.RetryAt is not { } retryAt)
            return FitStatus($"{symbols.Failed} starting", "start");

        var seconds = Math.Max(0, (int)Math.Ceiling((retryAt - now).TotalSeconds));
        if (seconds == 0)
        {
            var retrying = $"{symbols.Failed} retrying";
            return FitStatus(retrying, squeezeRetry ? symbols.Failed + "due" : preferMarkedRetry ? retrying : "retry");
        }

        var countdown = seconds.ToString(CultureInfo.InvariantCulture) + "s";
        var status = FitStatus($"{symbols.Failed} retry in {countdown}", $"{symbols.Failed} {countdown}");
        return squeezeRetry && CellWidth(status) > width ? symbols.Failed + countdown : status;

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
            remaining -= cells;
            end += length;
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

    private sealed record PortRow(PortStatus Port, string Container, string Local, string Remote, bool ShowRemote, string? Pair, string? StackedStatus, string? Detail);

    private sealed record Symbols(string Ok, string Failed, string FailureDetail, string Ellipsis);
}
