using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;

namespace DockerPortMirror.Cli;

/// <summary>Where the options come from, in increasing order of precedence.</summary>
internal static class MirrorConfiguration
{
    public const string EnvironmentPrefix = "DOCKERPORTMIRROR_";

    /// <summary>The default configuration file: <c>%APPDATA%\DockerPortMirror\config.json</c> or <c>~/.config/DockerPortMirror/config.json</c>.</summary>
    public static string DefaultConfigFile { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "DockerPortMirror",
        "config.json");

    public static IConfigurationBuilder AddMirrorConfiguration(this IConfigurationBuilder configuration, MirrorCommandLine commandLine)
    {
        ArgumentNullException.ThrowIfNull(commandLine);
        var path = commandLine.ConfigFile?.FullName ?? DefaultConfigFile;
        var optional = commandLine.ConfigFile is null;
        if (commandLine.Profile is not { } name || string.Equals(name, "default", StringComparison.OrdinalIgnoreCase))
        {
            configuration.AddJsonFile(path, optional, reloadOnChange: false);
        }
        else
        {
            AddNamedProfile(configuration, path, optional, name);
        }

        configuration.AddEnvironmentVariables(EnvironmentPrefix);
        configuration.AddInMemoryCollection(commandLine.ToConfiguration());
        return configuration;
    }

    private static void AddNamedProfile(IConfigurationBuilder configuration, string path, bool optional, string name)
    {
        DockerPortMirrorException UnknownProfile() => new($"Unknown profile '{name}' in configuration file '{path}'.");

        string json;
        try
        {
            json = File.ReadAllText(path);
        }
        catch (IOException ex) when (optional && (ex is FileNotFoundException or DirectoryNotFoundException))
        {
            throw UnknownProfile();
        }

        // Keep the JSON provider's validation and global values, but resolve the profile from the
        // same file snapshot before flattening can turn a colon in a property name into a path.
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
        using var file = new ConfigurationManager();
        file.AddJsonStream(stream);
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions
        {
            AllowTrailingCommas = true,
            CommentHandling = JsonCommentHandling.Skip,
        });
        var profiles = GetObjectProperty(document.RootElement, "Profiles");
        if (profiles.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Object))
            throw new DockerPortMirrorException($"'Profiles' in configuration file '{path}' must be a JSON object to select profile '{name}'.");

        var profile = GetObjectProperty(profiles, name);
        if (profile.ValueKind == JsonValueKind.Undefined)
            throw UnknownProfile();
        if (profile.ValueKind != JsonValueKind.Object)
            throw new DockerPortMirrorException($"Profile '{name}' in configuration file '{path}' must be a JSON object.");

        // Missing session fields are not copied from the root, so binding leaves them at their defaults.
        configuration.AddInMemoryCollection(
            SelectSessionValues(profile, nameof(MirrorOptions.Context), nameof(MirrorOptions.SshTarget),
                nameof(MirrorOptions.BindAddress), nameof(MirrorOptions.PollSeconds))
            .Concat(SelectGlobalValues(file, nameof(MirrorOptions.Verbose), nameof(MirrorOptions.NoDashboard)))
            .ToArray());
    }

    private static JsonElement GetObjectProperty(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object)
            return default;

        JsonElement match = default;
        foreach (var property in element.EnumerateObject())
        {
            if (!string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                continue;
            if (match.ValueKind != JsonValueKind.Undefined)
                throw new FormatException($"The JSON property '{name}' is defined more than once.");
            match = property.Value;
        }

        return match;
    }

    private static IEnumerable<KeyValuePair<string, string?>> SelectSessionValues(JsonElement profile, params string[] keys)
    {
        foreach (var key in keys)
        {
            var value = GetObjectProperty(profile, key);
            // Use the same scalar strings as the JSON configuration provider.
            if (value.ValueKind is JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False)
                yield return new KeyValuePair<string, string?>(key, value.ToString());
        }
    }

    private static IEnumerable<KeyValuePair<string, string?>> SelectGlobalValues(ConfigurationManager file, params string[] keys) =>
        keys.Select(key => new KeyValuePair<string, string?>(key, file[key])).Where(pair => pair.Value is not null);
}
