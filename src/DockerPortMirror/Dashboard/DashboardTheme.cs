using System.Globalization;
using System.Text.Json;
using Spectre.Console;

namespace DockerPortMirror.Dashboard;

/// <summary>The foreground palette for the live dashboard.</summary>
internal sealed record DashboardTheme
{
    public static DashboardTheme Default { get; } = new();

    public Color ConnectionBorder { get; init; } = new(0xB0, 0x60, 0xFF);
    public Color PortsBorder { get; init; } = new(0x00, 0xD9, 0xFF);
    public Color LogBorder { get; init; } = new(0xFF, 0x69, 0xB4);
    public Color Title { get; init; } = new(0xFF, 0xB3, 0xF0);
    public Color Content { get; init; } = new(0xF2, 0xE9, 0xFF);
    public Color Muted { get; init; } = new(0xA9, 0x9B, 0xC2);
    public Color Success { get; init; } = new(0x00, 0xFF, 0x9C);
    public Color Warning { get; init; } = new(0xFF, 0xD1, 0x66);
    public Color Error { get; init; } = new(0xFF, 0x52, 0x77);
    public Color FigletStart { get; init; } = new(0x80, 0x00, 0xFF);
    public Color FigletEnd { get; init; } = new(0xFF, 0x69, 0xB4);

    public static DashboardTheme Load(FileInfo? file)
    {
        if (file is null)
            return Default;

        try
        {
            using var stream = file.OpenRead();
            using var document = JsonDocument.Parse(stream);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                throw Invalid(file, "Expected a JSON object.");

            var theme = Default;
            foreach (var property in document.RootElement.EnumerateObject())
            {
                var color = ParseColor(file, property);
                theme = property.Name switch
                {
                    nameof(ConnectionBorder) => theme with { ConnectionBorder = color },
                    nameof(PortsBorder) => theme with { PortsBorder = color },
                    nameof(LogBorder) => theme with { LogBorder = color },
                    nameof(Title) => theme with { Title = color },
                    nameof(Content) => theme with { Content = color },
                    nameof(Muted) => theme with { Muted = color },
                    nameof(Success) => theme with { Success = color },
                    nameof(Warning) => theme with { Warning = color },
                    nameof(Error) => theme with { Error = color },
                    nameof(FigletStart) => theme with { FigletStart = color },
                    nameof(FigletEnd) => theme with { FigletEnd = color },
                    _ => throw Invalid(file, $"Unknown property '{property.Name}'."),
                };
            }

            return theme;
        }
        catch (JsonException ex)
        {
            throw Invalid(file, $"Malformed JSON at line {ex.LineNumber + 1}, byte {ex.BytePositionInLine + 1}.", ex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw Invalid(file, $"Could not read file. {ex.Message}", ex);
        }
    }

    private static Color ParseColor(FileInfo file, JsonProperty property)
    {
        if (property.Value.ValueKind != JsonValueKind.String
            || property.Value.GetString() is not { Length: 7 } text
            || text[0] != '#'
            || !ContainsOnlyHexDigits(text.AsSpan(1)))
        {
            throw Invalid(file, $"Property '{property.Name}' must be a string in #RRGGBB format.");
        }

        var rgb = int.Parse(text.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
        return new Color((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
    }

    private static bool ContainsOnlyHexDigits(ReadOnlySpan<char> text)
    {
        foreach (var character in text)
        {
            if (!char.IsAsciiHexDigit(character))
                return false;
        }

        return true;
    }

    private static DockerPortMirrorException Invalid(FileInfo file, string message, Exception? inner = null) =>
        inner is null
            ? new($"Invalid dashboard theme '{file.FullName}'. {message}")
            : new($"Invalid dashboard theme '{file.FullName}'. {message}", inner);
}
