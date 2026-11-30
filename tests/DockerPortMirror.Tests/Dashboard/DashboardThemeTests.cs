using System.Text.Json;
using DockerPortMirror.Dashboard;
using Spectre.Console;

namespace DockerPortMirror.Tests.Dashboard;

public sealed class DashboardThemeTests
{
    [Fact]
    public void Default_and_empty_object_use_the_neon_palette()
    {
        var theme = DashboardTheme.Load(null);
        Assert.Equal(new Color(0, 0, 0), theme.Background);
        Assert.Equal(new Color(176, 96, 255), theme.ConnectionBorder);
        Assert.Equal(new Color(0, 217, 255), theme.PortsBorder);
        Assert.Equal(new Color(255, 105, 180), theme.LogBorder);
        Assert.Equal(new Color(255, 179, 240), theme.Title);
        Assert.Equal(new Color(242, 233, 255), theme.Content);
        Assert.Equal(new Color(169, 155, 194), theme.Muted);
        Assert.Equal(new Color(0, 255, 156), theme.Success);
        Assert.Equal(new Color(255, 209, 102), theme.Warning);
        Assert.Equal(new Color(255, 82, 119), theme.Error);
        Assert.Equal(new Color(128, 0, 255), theme.FigletStart);
        Assert.Equal(new Color(255, 105, 180), theme.FigletEnd);
        Assert.Equal(theme, LoadJson("{}"));
    }

    [Fact]
    public void Generated_file_is_complete_and_can_be_edited_and_renamed()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(directory.FullName, "theme.json");
            var renamedPath = Path.Combine(directory.FullName, "custom.json");
            using (var stream = File.Create(path))
                DashboardTheme.WriteDefault(stream);

            var json = File.ReadAllText(path);
            using var document = JsonDocument.Parse(json);
            var colors = typeof(DashboardTheme).GetProperties()
                .Where(property => property.PropertyType == typeof(Color))
                .ToDictionary(property => property.Name, property => (Color)property.GetValue(DashboardTheme.Default)!);
            var entries = document.RootElement.EnumerateObject().ToArray();
            Assert.Equal(colors.Count, entries.Length);
            foreach (var entry in entries)
            {
                Assert.True(colors.Remove(entry.Name, out var color), $"Unexpected or duplicate property: {entry.Name}");
                Assert.Equal($"#{color.R:X2}{color.G:X2}{color.B:X2}", entry.Value.GetString());
            }
            Assert.Contains("\n  ", json, StringComparison.Ordinal);
            Assert.Equal(DashboardTheme.Default, DashboardTheme.Load(new FileInfo(path)));

            File.WriteAllText(path, json.Replace("#000000", "#123456", StringComparison.Ordinal)
                .Replace("#8000FF", "#ABCDEF", StringComparison.Ordinal));
            File.Move(path, renamedPath);

            Assert.Equal(DashboardTheme.Default with { Background = new Color(18, 52, 86), FigletStart = new Color(171, 205, 239) },
                DashboardTheme.Load(new FileInfo(renamedPath)));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void Relative_file_can_override_only_some_colors()
    {
        var path = Path.GetRelativePath(Environment.CurrentDirectory, Path.GetTempFileName());
        try
        {
            File.WriteAllText(path, """{"Title":"#AbCdEf","FigletEnd":"#001234"}""");
            Assert.Equal(DashboardTheme.Default with { Title = new Color(171, 205, 239), FigletEnd = new Color(0, 18, 52) },
                DashboardTheme.Load(new FileInfo(path)));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("{", "Malformed JSON")]
    [InlineData("[]", "Expected a JSON object")]
    [InlineData("null", "Expected a JSON object")]
    [InlineData("""{"Other":"#123456"}""", "Unknown property 'Other'")]
    [InlineData("""{"Title":null}""", "Property 'Title'")]
    [InlineData("""{"Title":123456}""", "Property 'Title'")]
    [InlineData("""{"background":"#123456"}""", "Unknown property 'background'")]
    [InlineData("""{"Background":null}""", "Property 'Background' must be a string in #RRGGBB format")]
    [InlineData("""{"Background":"#123"}""", "Property 'Background' must be a string in #RRGGBB format")]
    [InlineData("""{"Title":{}}""", "Property 'Title'")]
    [InlineData("""{"Title":"blue"}""", "Property 'Title'")]
    [InlineData("""{"Title":"#GGGGGG"}""", "Property 'Title'")]
    [InlineData("""{"Title":"#12345678"}""", "Property 'Title'")]
    [InlineData("""{"Title":"#12345\u0000"}""", "Property 'Title'")]
    [InlineData("""{"Title":"\uD800"}""", "Property 'Title' contains invalid Unicode")]
    [InlineData("""{"Title":"\uDC00"}""", "Property 'Title' contains invalid Unicode")]
    [InlineData("""{"\uD800":"#123456"}""", "A property name contains invalid Unicode")]
    public void Invalid_file_contents_name_the_file_and_problem(string json, string message)
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, json);
            AssertLoadError(path, message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Missing_or_unreadable_file_names_the_path()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            AssertLoadError(Path.Combine(directory.FullName, "missing.json"), "Could not read file");
            AssertLoadError(directory.FullName, "Could not read file");
        }
        finally
        {
            directory.Delete();
        }
    }

    private static void AssertLoadError(string path, string message)
    {
        var error = Assert.Throws<DockerPortMirrorException>(() => DashboardTheme.Load(new FileInfo(path)));
        Assert.Contains(path, error.Message, StringComparison.Ordinal);
        Assert.Contains(message, error.Message, StringComparison.Ordinal);
    }

    private static DashboardTheme LoadJson(string json)
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, json);
            return DashboardTheme.Load(new FileInfo(path));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
