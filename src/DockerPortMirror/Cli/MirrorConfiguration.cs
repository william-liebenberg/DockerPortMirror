using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;

namespace DockerPortMirror.Cli;

/// <summary>Where the options come from, in increasing order of precedence.</summary>
internal static class MirrorConfiguration
{
    public const string EnvironmentPrefix = "DOCKERPORTMIRROR_";

    /// <summary>The default configuration file: <c>%APPDATA%\DockerPortMirror\config.json</c> or <c>$XDG_CONFIG_HOME/DockerPortMirror/config.json</c> (defaulting to <c>~/.config</c>).</summary>
    public static string DefaultConfigFile { get; } = Path.Combine(
        GetConfigDirectory(),
        "DockerPortMirror",
        "config.json");

    private static string GetConfigDirectory()
    {
        if (OperatingSystem.IsWindows())
            return Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

        var xdgConfigHome = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        if (!string.IsNullOrEmpty(xdgConfigHome))
            return xdgConfigHome;

        var home = Environment.GetEnvironmentVariable("HOME");
        if (string.IsNullOrEmpty(home))
            home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(home, ".config");
    }

    public static void AddMirrorConfiguration(this ConfigurationManager configuration, MirrorCommandLine commandLine)
    {
        ArgumentNullException.ThrowIfNull(commandLine);
        var path = commandLine.ConfigFile?.FullName ?? DefaultConfigFile;
        var optional = commandLine.ConfigFile is null;
        var name = commandLine.Profile;
        IReadOnlyList<string> nonScalarFields = [];
        if (name is null || string.Equals(name, "default", StringComparison.OrdinalIgnoreCase))
        {
            configuration.AddJsonFile(path, optional, reloadOnChange: false);
        }
        else
        {
            nonScalarFields = AddNamedProfile(configuration, path, optional, name);
        }

        configuration.AddEnvironmentVariables(EnvironmentPrefix);
        configuration.AddInMemoryCollection(commandLine.ToConfiguration());

        // Only an effective non-scalar value is an error; higher-precedence sources can replace it.
        foreach (var field in nonScalarFields)
        {
            if (configuration[field] is null)
                throw new DockerPortMirrorException($"Invalid configuration. Field '{field}' in profile '{name}' in configuration file '{path}' must be a scalar value, not an object or array.");
        }
    }

    private static List<string> AddNamedProfile(IConfigurationBuilder configuration, string path, bool optional, string name)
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

        var selectedValues = new Dictionary<string, string?>();
        var nonScalarFields = new List<string>();
        AddSessionValue(nameof(MirrorOptions.Context));
        AddSessionValue(nameof(MirrorOptions.SshTarget));
        AddSessionValue(nameof(MirrorOptions.BindAddress));
        AddSessionValue(nameof(MirrorOptions.PollSeconds));
        AddGlobalValue(nameof(MirrorOptions.Verbose));
        AddGlobalValue(nameof(MirrorOptions.NoDashboard));
        foreach (var entry in file.GetSection(nameof(MirrorOptions.Maps)).AsEnumerable())
            selectedValues.Add(entry.Key, entry.Value);
        configuration.AddInMemoryCollection(selectedValues);
        return nonScalarFields;

        void AddSessionValue(string key)
        {
            var value = GetObjectProperty(profile, key);
            switch (value.ValueKind)
            {
                case JsonValueKind.Object:
                case JsonValueKind.Array:
                    nonScalarFields.Add(key);
                    // Mask any earlier provider so only an environment or CLI override can satisfy the check.
                    selectedValues.Add(key, null);
                    break;
                case JsonValueKind.Null:
                    // Preserve an explicit null for binding just as the JSON provider does.
                    selectedValues.Add(key, null);
                    break;
                case JsonValueKind.String:
                case JsonValueKind.Number:
                case JsonValueKind.True:
                case JsonValueKind.False:
                    // Use the same scalar strings as the JSON configuration provider.
                    selectedValues.Add(key, value.ToString());
                    break;
                case JsonValueKind.Undefined:
                    // Missing session values are not copied from the root; binding leaves them at their defaults.
                    break;
            }
        }

        void AddGlobalValue(string key)
        {
            if (file[key] is { } value)
                selectedValues.Add(key, value);
        }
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
}
