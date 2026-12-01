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
            // Resolve the profile from the chosen file alone, before adding any overrides.
            using var file = new ConfigurationManager();
            file.AddJsonFile(path, optional, reloadOnChange: false);
            var profile = file.GetSection("Profiles").GetChildren()
                .FirstOrDefault(child => string.Equals(child.Key, name, StringComparison.OrdinalIgnoreCase));
            if (profile is null)
                throw new DockerPortMirrorException($"Unknown profile '{name}' in configuration file '{path}'.");
            if (profile.Value is not null)
                throw new DockerPortMirrorException($"Profile '{name}' in configuration file '{path}' must be a JSON object.");

            // Copy only the selected session fields and the flat output fields. Missing session fields
            // are not copied from the root, so binding leaves them at their MirrorOptions defaults.
            configuration.AddInMemoryCollection(
                SelectValues(profile, nameof(MirrorOptions.Context), nameof(MirrorOptions.SshTarget),
                    nameof(MirrorOptions.BindAddress), nameof(MirrorOptions.PollSeconds))
                .Concat(SelectValues(file, nameof(MirrorOptions.Verbose), nameof(MirrorOptions.NoDashboard))));
        }

        configuration.AddEnvironmentVariables(EnvironmentPrefix);
        configuration.AddInMemoryCollection(commandLine.ToConfiguration());
        return configuration;
    }

    private static IEnumerable<KeyValuePair<string, string?>> SelectValues(IConfiguration section, params string[] keys) =>
        section.GetChildren().Where(child => keys.Contains(child.Key, StringComparer.OrdinalIgnoreCase))
            .Select(child => new KeyValuePair<string, string?>(child.Key, child.Value));
}
