using System.Collections;
using DockerPortMirror.Cli;
using Microsoft.Extensions.Configuration;

namespace DockerPortMirror.Tests.Cli;

[CollectionDefinition(nameof(MirrorConfigurationTests), DisableParallelization = true)]
public sealed class MirrorConfigurationTestGroup;

[Collection(nameof(MirrorConfigurationTests))]
public sealed class MirrorConfigurationTests : IDisposable
{
    private const string ExampleConfig = """
        {
          "Context": "flat-context",
          "SshTarget": "flat-host",
          "BindAddress": "localhost",
          "PollSeconds": 5,
          "Verbose": true,
          "NoDashboard": true,
          "Profiles": {
            "default": { "Context": "not-the-default" },
            "Office": {
              "Context": "office-context",
              "SshTarget": "office-host",
              "BindAddress": "localhost",
              "PollSeconds": 7,
              "Verbose": false,
              "NoDashboard": false
            },
            "travel": { "Context": "travel-context" },
            "empty": {}
          }
        }
        """;

    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory();
    private readonly Dictionary<string, string?> _savedEnvironment = ReadMirrorEnvironment();

    public MirrorConfigurationTests() => ClearMirrorEnvironment();

    [Theory]
    [InlineData(null)]
    [InlineData("DeFaUlT")]
    public void Flat_and_explicit_default_use_root_settings(string? profile)
    {
        var options = Load(ExampleConfig, new MirrorCommandLine(Profile: profile));

        Assert.Equal("flat-context", options.Context);
        Assert.Equal("flat-host", options.SshTarget);
        Assert.Equal("localhost", options.BindAddress);
        Assert.Equal(5, options.PollSeconds);
        Assert.True(options.Verbose);
        Assert.True(options.NoDashboard);
    }

    [Fact]
    public void Named_profile_selects_session_fields_case_insensitively_and_keeps_global_output_settings()
    {
        var options = Load(ExampleConfig, new MirrorCommandLine(Profile: "oFFIce"));

        Assert.Equal("office-context", options.Context);
        Assert.Equal("office-host", options.SshTarget);
        Assert.Equal("localhost", options.BindAddress);
        Assert.Equal(7, options.PollSeconds);
        Assert.True(options.Verbose);
        Assert.True(options.NoDashboard);
    }

    [Fact]
    public void Colon_delimited_keys_do_not_supply_fields_to_an_existing_profile()
    {
        const string json = """
            {
              // Select only properties inside the Office object.
              "profiles": {
                "Office": { "context": "office-context" },
                "office:SshTarget": "other-host",
              },
              "Profiles:office:PollSeconds": 99,
            }
            """;
        var options = Load(json, new MirrorCommandLine(Profile: "office"));

        Assert.Equal("office-context", options.Context);
        Assert.Null(options.SshTarget);
        Assert.Equal(MirrorOptions.DefaultPollSeconds, options.PollSeconds);
    }

    [Theory]
    [InlineData("travel", "travel-context")]
    [InlineData("empty", null)]
    public void Omitted_fields_use_builtin_defaults_and_do_not_inherit_flat_or_other_profiles(string profile, string? context)
    {
        var options = Load(ExampleConfig, new MirrorCommandLine(Profile: profile));

        Assert.Equal(context, options.Context);
        Assert.Null(options.SshTarget);
        Assert.Equal(MirrorOptions.DefaultBindAddress, options.BindAddress);
        Assert.Equal(MirrorOptions.DefaultPollSeconds, options.PollSeconds);
    }

    [Fact]
    public void Empty_flat_file_uses_builtin_defaults()
    {
        var options = Load("{}", new MirrorCommandLine());

        Assert.Null(options.Context);
        Assert.Null(options.SshTarget);
        Assert.Equal(MirrorOptions.DefaultBindAddress, options.BindAddress);
        Assert.Equal(MirrorOptions.DefaultPollSeconds, options.PollSeconds);
        Assert.False(options.Verbose);
        Assert.False(options.NoDashboard);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("office")]
    public void Environment_overrides_file_and_cli_overrides_environment(string? profile)
    {
        SetEnvironment("Context", "env-context");
        SetEnvironment("SshTarget", "env-host");
        SetEnvironment("BindAddress", "127.0.0.1");
        SetEnvironment("PollSeconds", "11");
        SetEnvironment("Verbose", "false");
        SetEnvironment("NoDashboard", "false");
        SetEnvironment("Profiles__Office__Context", "ignored-context");
        SetEnvironment("Profile", "ignored-profile");

        var options = Load(ExampleConfig, new MirrorCommandLine(Profile: profile));
        Assert.Equal("env-context", options.Context);
        Assert.Equal("env-host", options.SshTarget);
        Assert.Equal("127.0.0.1", options.BindAddress);
        Assert.Equal(11, options.PollSeconds);
        Assert.False(options.Verbose);
        Assert.False(options.NoDashboard);

        options = Load(ExampleConfig, new MirrorCommandLine("cli-context", "cli-host", "localhost", 13, true, NoDashboard: true, Profile: profile));
        Assert.Equal("cli-context", options.Context);
        Assert.Equal("cli-host", options.SshTarget);
        Assert.Equal("localhost", options.BindAddress);
        Assert.Equal(13, options.PollSeconds);
        Assert.True(options.Verbose);
        Assert.True(options.NoDashboard);
    }

    [Fact]
    public void Environment_cannot_define_a_profile_missing_from_the_file()
    {
        SetEnvironment("Profiles__missing__Context", "env-context");

        var error = Assert.Throws<DockerPortMirrorException>(() => Load(ExampleConfig, new MirrorCommandLine(Profile: "missing")));

        Assert.Contains("Unknown profile 'missing'", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Environment_and_cli_can_replace_non_scalar_fields_in_a_selected_profile()
    {
        const string json = """
            {
              "Profiles": {
                "office": { "Context": ["remote"], "PollSeconds": {} },
                "other": { "SshTarget": {} }
              }
            }
            """;
        SetEnvironment("Context", "env-context");
        var options = Load(json, new MirrorCommandLine(PollSeconds: 10, Profile: "office"));

        Assert.Equal("env-context", options.Context);
        Assert.Equal(10, options.PollSeconds);
        Assert.Null(options.SshTarget);
    }

    [Theory]
    [InlineData("""{"Profiles":{"office":{"BindAddress":"0.0.0.0","PollSeconds":0}}}""")]
    [InlineData("""{"Profiles":{"office":{"BindAddress":null,"PollSeconds":null}}}""")]
    public void Only_effective_bind_and_poll_values_are_validated(string json)
    {
        var validator = new MirrorOptionsValidator();
        var commandLine = new MirrorCommandLine(Profile: "office");

        var invalid = validator.Validate(null, Load(json, commandLine));
        Assert.True(invalid.Failed);
        Assert.Contains(invalid.Failures, message => message.Contains("bind address", StringComparison.Ordinal));
        Assert.Contains(invalid.Failures, message => message.Contains("poll interval", StringComparison.Ordinal));

        SetEnvironment("BindAddress", "localhost");
        var valid = validator.Validate(null, Load(json, commandLine with { PollSeconds = 10 }));
        Assert.True(valid.Succeeded);
    }

    private MirrorOptions Load(string json, MirrorCommandLine commandLine)
    {
        var path = Path.Combine(_directory.FullName, "config.json");
        File.WriteAllText(path, json);
        using var configuration = new ConfigurationManager();
        configuration.AddMirrorConfiguration(commandLine with { ConfigFile = new FileInfo(path) });
        return configuration.Get<MirrorOptions>() ?? new MirrorOptions();
    }

    private static void SetEnvironment(string key, string value) =>
        Environment.SetEnvironmentVariable(MirrorConfiguration.EnvironmentPrefix + key, value);

    private static Dictionary<string, string?> ReadMirrorEnvironment() => Environment.GetEnvironmentVariables()
        .Cast<DictionaryEntry>()
        .Where(entry => ((string)entry.Key).StartsWith(MirrorConfiguration.EnvironmentPrefix, StringComparison.OrdinalIgnoreCase))
        .ToDictionary(entry => (string)entry.Key, entry => (string?)entry.Value);

    private static void ClearMirrorEnvironment()
    {
        foreach (var key in ReadMirrorEnvironment().Keys)
            Environment.SetEnvironmentVariable(key, null);
    }

    public void Dispose()
    {
        ClearMirrorEnvironment();
        foreach (var entry in _savedEnvironment)
            Environment.SetEnvironmentVariable(entry.Key, entry.Value);
        _directory.Delete(recursive: true);
    }
}
