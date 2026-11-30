using System.Globalization;
using System.Text.Json;
using Spectre.Console;

namespace DockerPortMirror.Dashboard;

/// <summary>The palette for the live dashboard.</summary>
internal sealed record DashboardTheme
{
    public static DashboardTheme Default { get; } = new();

    // Keep the neon foregrounds legible regardless of the terminal's default background.
    public Color Background { get; init; } = new(0, 0, 0);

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

    public static void WriteDefault(string path)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true });
        writer.WriteStartObject();
        WriteColor(nameof(Background), Default.Background);
        WriteColor(nameof(ConnectionBorder), Default.ConnectionBorder);
        WriteColor(nameof(PortsBorder), Default.PortsBorder);
        WriteColor(nameof(LogBorder), Default.LogBorder);
        WriteColor(nameof(Title), Default.Title);
        WriteColor(nameof(Content), Default.Content);
        WriteColor(nameof(Muted), Default.Muted);
        WriteColor(nameof(Success), Default.Success);
        WriteColor(nameof(Warning), Default.Warning);
        WriteColor(nameof(Error), Default.Error);
        WriteColor(nameof(FigletStart), Default.FigletStart);
        WriteColor(nameof(FigletEnd), Default.FigletEnd);
        writer.WriteEndObject();

        void WriteColor(string name, Color color) => writer.WriteString(name, $"#{color.R:X2}{color.G:X2}{color.B:X2}");
    }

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
            var properties = document.RootElement.EnumerateObject();
            while (properties.MoveNext())
            {
                JsonProperty property;
                string name;
                try
                {
                    property = properties.Current;
                    name = property.Name;
                }
                catch (InvalidOperationException ex)
                {
                    throw Invalid(file, "A property name contains invalid Unicode.", ex);
                }

                theme = name switch
                {
                    nameof(Background) => theme with { Background = ParseColor(file, name, property.Value) },
                    nameof(ConnectionBorder) => theme with { ConnectionBorder = ParseColor(file, name, property.Value) },
                    nameof(PortsBorder) => theme with { PortsBorder = ParseColor(file, name, property.Value) },
                    nameof(LogBorder) => theme with { LogBorder = ParseColor(file, name, property.Value) },
                    nameof(Title) => theme with { Title = ParseColor(file, name, property.Value) },
                    nameof(Content) => theme with { Content = ParseColor(file, name, property.Value) },
                    nameof(Muted) => theme with { Muted = ParseColor(file, name, property.Value) },
                    nameof(Success) => theme with { Success = ParseColor(file, name, property.Value) },
                    nameof(Warning) => theme with { Warning = ParseColor(file, name, property.Value) },
                    nameof(Error) => theme with { Error = ParseColor(file, name, property.Value) },
                    nameof(FigletStart) => theme with { FigletStart = ParseColor(file, name, property.Value) },
                    nameof(FigletEnd) => theme with { FigletEnd = ParseColor(file, name, property.Value) },
                    _ => throw Invalid(file, $"Unknown property '{name}'."),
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

    private static Color ParseColor(FileInfo file, string name, JsonElement value)
    {
        string? text;
        try
        {
            text = value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        }
        catch (InvalidOperationException ex)
        {
            throw Invalid(file, $"Property '{name}' contains invalid Unicode.", ex);
        }

        if (text is not { Length: 7 } || text[0] != '#' || !ContainsOnlyHexDigits(text.AsSpan(1)))
            throw Invalid(file, $"Property '{name}' must be a string in #RRGGBB format.");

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
