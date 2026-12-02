using System.Net;
using System.Text.RegularExpressions;
using DockerPortMirror.Cli;
using DockerPortMirror.Dashboard;
using DockerPortMirror.Diagnostics;
using DockerPortMirror.Mirroring;
using DockerPortMirror.Tests.Fakes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Spectre.Console;
using Spectre.Console.Testing;

namespace DockerPortMirror.Tests.Dashboard;

public sealed class DashboardServiceTests
{
    [Fact]
    public async Task Theme_and_startup_punchlines_are_used_in_initial_refreshed_and_final_frames()
    {
        var token = TestContext.Current.CancellationToken;
        var options = Options.Create(new MirrorOptions());
        var status = new MirrorStatus();
        var log = new DashboardLog(TimeProvider.System);
        var random = new StartupRandom();
        var theme = DashboardTheme.Default with { FigletStart = new Color(10, 20, 30), Title = new Color(40, 50, 60) };
        using var loggerFactory = LoggerFactory.Create(logging => logging.AddMirrorDashboard(log, verbose: false));
        using var console = new TestConsole().Width(120).Height(30).Interactive().SupportsUnicode(true).Colors(ColorSystem.TrueColor).EmitAnsiSequences();
        using var service = new DashboardService(status, log, options, TimeProvider.System, theme, console, random);
        using var figlet = new TestConsole().Width(120);
        figlet.Write(new FigletText(AppInfo.Name));
        var firstBannerRow = figlet.Lines[0].TrimEnd();
        var styledBanner = "\x1b[38;2;10;20;30;48;2;0;0;0m" + firstBannerRow;
        const string styledLogTitle = "\x1b[38;2;40;50;60;48;2;0;0;0mLog";

        await service.StartAsync(token);
        await WaitUntilAsync(() => LastFrame(console.Output, styledBanner).Contains(styledLogTitle, StringComparison.Ordinal), token);
        var initialFrame = WithoutAnsi(LastFrame(console.Output, styledBanner));
        Assert.Contains("Waiting for Docker", initialFrame, StringComparison.Ordinal);
        AssertPunchlines(initialFrame);

        await using (var reconciler = new TunnelReconciler(new FakeTunnelFactory(), TimeProvider.System, options, status, loggerFactory.CreateLogger<TunnelReconciler>()))
        {
            await reconciler.ReconcileAsync(new HashSet<PublishedPort> { new(IPAddress.Any, 5432, "postgres") }, token);
            await WaitUntilAsync(() =>
            {
                var frame = LastFrame(console.Output, styledBanner);
                return frame.Contains("● open", StringComparison.Ordinal) && frame.Contains("➕ localhost:5432", StringComparison.Ordinal)
                    && frame.Contains(styledLogTitle, StringComparison.Ordinal);
            }, token);
            var refreshedFrame = WithoutAnsi(LastFrame(console.Output, styledBanner));
            AssertStackedPanels(refreshedFrame, portCount: 1);
            AssertPunchlines(refreshedFrame);
            await reconciler.ReconcileAsync(new HashSet<PublishedPort>(), token);
        }

        // The host stops the mirror first: its last lines are in the log before the dashboard stops.
        log.Add(LogLevel.Information, 6, "Stopping tunnels...");
        await service.StopAsync(token);

        var styledFinal = LastFrame(console.Output, styledBanner);
        Assert.Contains(styledLogTitle, styledFinal, StringComparison.Ordinal);
        var finalFrame = WithoutAnsi(styledFinal);
        Assert.StartsWith(firstBannerRow, finalFrame, StringComparison.Ordinal);
        AssertPunchlines(finalFrame);
        Assert.Equal(2, random.DrawCount);
        AssertStackedPanels(finalFrame, portCount: 0);
        Assert.DoesNotContain("● open", finalFrame, StringComparison.Ordinal);
        Assert.Contains("➕ localhost:5432", finalFrame, StringComparison.Ordinal);
        Assert.Contains("➖ localhost:5432 (postgres)", finalFrame, StringComparison.Ordinal);
        Assert.Contains("Stopping tunnels...", finalFrame, StringComparison.Ordinal);
    }

    private static void AssertPunchlines(string frame)
    {
        var lines = frame.Split('\n');
        var first = Array.FindIndex(lines, line => line.TrimEnd() == "Remote Docker, local ports.");
        Assert.True(first >= 0, frame);
        Assert.Equal("Aspire on Windows, Docker on the Mac, localhost in between.", lines[first + 1].TrimEnd());
    }

    private sealed class StartupRandom : Random
    {
        public int DrawCount { get; private set; }

        public override int Next(int maxValue) => DrawCount++ % maxValue;
    }

    [Theory]
    [InlineData(79)]
    [InlineData(120)]
    public async Task Short_live_frame_crops_the_bottom_not_the_banner(int width)
    {
        var token = TestContext.Current.CancellationToken;
        var log = new DashboardLog(TimeProvider.System);
        log.Add(LogLevel.Information, 0, "This log is below the fold.");
        using var console = new TestConsole().Width(width).Height(8).Interactive().SupportsUnicode(true);
        using var service = new DashboardService(new MirrorStatus(), log, Options.Create(new MirrorOptions()), TimeProvider.System, DashboardTheme.Default, console);
        using var figlet = new TestConsole().Width(120);
        figlet.Write(new FigletText(AppInfo.Name));
        var firstBannerRow = figlet.Lines[0][..Math.Min(width, figlet.Lines[0].Length)].TrimEnd();

        await service.StartAsync(token);
        await WaitUntilAsync(() => console.Output.Contains(firstBannerRow, StringComparison.Ordinal), token);
        var liveOutput = console.Output;
        await service.StopAsync(token);
        Assert.DoesNotContain("This log is below the fold.", liveOutput, StringComparison.Ordinal);
    }

    private static string WithoutAnsi(string text) => Regex.Replace(text, @"\x1b\[[0-?]*[ -/]*[@-~]", "");

    private static void AssertStackedPanels(string frame, int portCount)
    {
        var lines = frame.Split('\n');
        var connection = Array.FindIndex(lines, line => line.StartsWith($"╭─{AppInfo.Name} ", StringComparison.Ordinal));
        var ports = Array.FindIndex(lines, line => line.Contains($"╭─Mirrored ports ({portCount})─", StringComparison.Ordinal));
        var log = Array.FindIndex(lines, line => line.Contains("╭─Log─", StringComparison.Ordinal));
        Assert.True(connection >= 0, frame);
        Assert.True(connection < ports && ports < log, frame);
    }

    private static string LastFrame(string output, string firstBannerRow)
    {
        var start = output.LastIndexOf(firstBannerRow, StringComparison.Ordinal);
        return start < 0 ? "" : output[start..];
    }

    private static async Task WaitUntilAsync(Func<bool> condition, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (!condition() && DateTime.UtcNow < deadline)
            await Task.Delay(50, cancellationToken);
        Assert.True(condition());
    }
}
