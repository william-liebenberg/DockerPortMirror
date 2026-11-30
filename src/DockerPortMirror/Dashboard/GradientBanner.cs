using DockerPortMirror.Diagnostics;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace DockerPortMirror.Dashboard;

/// <summary>Draws the application name as a figlet with a top-to-bottom purple-to-pink gradient.</summary>
internal sealed class GradientBanner : Renderable
{
    private static readonly Color Purple = new(0x80, 0x00, 0xFF);
    private static readonly Color Pink = new(0xFF, 0x69, 0xB4);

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
        for (var row = 0; row < lines.Count; row++)
        {
            if (row > 0)
                yield return Segment.LineBreak;

            var progress = lines.Count > 1 ? (double)row / (lines.Count - 1) : 0;
            var style = new Style(new Color(
                Interpolate(Purple.R, Pink.R, progress),
                Interpolate(Purple.G, Pink.G, progress),
                Interpolate(Purple.B, Pink.B, progress)));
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
