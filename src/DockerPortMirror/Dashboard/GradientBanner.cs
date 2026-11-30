using DockerPortMirror.Diagnostics;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace DockerPortMirror.Dashboard;

/// <summary>Draws the application name as a figlet with a top-to-bottom foreground gradient.</summary>
internal sealed class GradientBanner(DashboardTheme theme) : Renderable
{
    private readonly IRenderable _figlet = new FigletText(AppInfo.Name);

    protected override Measurement Measure(RenderOptions options, int maxWidth)
    {
        var width = Math.Min(maxWidth, _figlet.Measure(options, int.MaxValue).Max);
        return new Measurement(width, width);
    }

    protected override IEnumerable<Segment> Render(RenderOptions options, int maxWidth)
    {
        // Render at full width so the font never drops glyphs or wraps on narrow terminals.
        var lines = Segment.SplitLines(_figlet.Render(options, int.MaxValue));
        var start = theme.FigletStart;
        var end = theme.FigletEnd;
        for (var row = 0; row < lines.Count; row++)
        {
            if (row > 0)
                yield return Segment.LineBreak;

            var progress = lines.Count > 1 ? (double)row / (lines.Count - 1) : 0;
            var style = new Style(new Color(
                Interpolate(start.R, end.R, progress),
                Interpolate(start.G, end.G, progress),
                Interpolate(start.B, end.B, progress)));
            var remaining = maxWidth;
            foreach (var segment in lines[row])
            {
                // The default figlet font is ASCII, so each character occupies one cell.
                var length = Math.Min(remaining, segment.Text.Length);
                if (length == 0)
                    break;

                yield return new Segment(segment.Text[..length], style);
                remaining -= length;
            }
        }
    }

    private static byte Interpolate(byte start, byte end, double progress) =>
        (byte)Math.Round(start + (end - start) * progress);
}
