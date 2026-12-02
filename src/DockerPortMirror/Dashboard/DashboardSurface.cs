using Spectre.Console;
using Spectre.Console.Rendering;

namespace DockerPortMirror.Dashboard;

/// <summary>Applies a background to the dashboard without changing its layout or the terminal's defaults.</summary>
internal sealed class DashboardSurface(IRenderable content, Color background) : Renderable
{
    protected override Measurement Measure(RenderOptions options, int maxWidth) => content.Measure(options, maxWidth);

    protected override IEnumerable<Segment> Render(RenderOptions options, int maxWidth)
    {
        foreach (var segment in content.Render(options, maxWidth))
        {
            if (segment.IsLineBreak)
            {
                yield return segment;
                continue;
            }

            var style = segment.Style;
            yield return new Segment(segment.Text, new Style(style.Foreground, background, style.Decoration));
        }
    }
}
