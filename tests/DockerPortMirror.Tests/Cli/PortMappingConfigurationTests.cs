using System.CommandLine;
using System.Text;
using DockerPortMirror.Cli;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace DockerPortMirror.Tests.Cli;

public sealed class PortMappingConfigurationTests
{
    [Fact]
    public async Task File_environment_and_cli_merge_per_remote_port()
    {
        var path = Path.GetTempFileName();
        const string env5432 = "DOCKERPORTMIRROR_MAPS__5432";
        const string env8080 = "DOCKERPORTMIRROR_MAPS__8080";
        var previous5432 = Environment.GetEnvironmentVariable(env5432);
        var previous8080 = Environment.GetEnvironmentVariable(env8080);
        try
        {
            await File.WriteAllTextAsync(path, """
                { "Maps": { "5432": "25432", "8080": "28080", "9000": "19000" } }
                """, TestContext.Current.CancellationToken);
            Environment.SetEnvironmentVariable(env5432, "35432");
            Environment.SetEnvironmentVariable(env8080, "18080");

            var command = MirrorCommand.Create((commandLine, _) =>
            {
                using var configuration = new ConfigurationManager();
                configuration.AddMirrorConfiguration(commandLine);
                var maps = BindOptions(configuration).Maps;

                Assert.Equal("15432", maps["5432"]);
                Assert.Equal("18080", maps["8080"]);
                Assert.Equal("19000", maps["9000"]);
                Assert.Equal("65535", maps["1"]);
                return Task.FromResult(0);
            });

            var result = await command.Parse(["--config", path, "--map", "5432:15432", "--map", "1:65535"])
                .InvokeAsync(cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal(0, result);
        }
        finally
        {
            Environment.SetEnvironmentVariable(env5432, previous5432);
            Environment.SetEnvironmentVariable(env8080, previous8080);
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("""{"Maps":{"5432":{"unexpected":"15432"}}}""", "5432:")]
    [InlineData("""{"Maps":{"5432":null}}""", "5432:")]
    [InlineData("""{"Maps":"5432:15432"}""", "Maps must be a dictionary")]
    [InlineData("""{"Maps":{"5432":"15432","8080":"15432"}}""", "both use local port 15432")]
    public void Invalid_json_mappings_fail_options_validation(string json, string expectedError)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
        using var configuration = new ConfigurationManager();
        configuration.AddJsonStream(stream);

        var error = Assert.Throws<OptionsValidationException>(() => BindOptions(configuration));
        Assert.Contains(expectedError, error.Message, StringComparison.Ordinal);
    }

    private static MirrorOptions BindOptions(IConfiguration configuration)
    {
        var services = new ServiceCollection();
        services.AddDockerPortMirror(configuration);
        using var provider = services.BuildServiceProvider();
        return provider.GetRequiredService<IOptions<MirrorOptions>>().Value;
    }
}
