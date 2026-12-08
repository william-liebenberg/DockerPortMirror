using DockerPortMirror.Cli;

namespace DockerPortMirror.Tests.Cli;

public sealed class MirrorOptionsValidatorTests
{
    private static readonly MirrorOptionsValidator Validator = new();

    [Fact]
    public void Defaults_are_valid()
    {
        Assert.True(Validator.Validate(null, new MirrorOptions()).Succeeded);
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("localhost")]
    [InlineData("LOCALHOST")]
    public void Loopback_bind_addresses_are_valid(string bindAddress)
    {
        Assert.True(Validator.Validate(null, new MirrorOptions { BindAddress = bindAddress }).Succeeded);
    }

    [Theory]
    [InlineData("0.0.0.0")]
    [InlineData("192.168.1.10")]
    [InlineData("")]
    public void Other_bind_addresses_are_rejected(string bindAddress)
    {
        var result = Validator.Validate(null, new MirrorOptions { BindAddress = bindAddress });

        Assert.True(result.Failed);
        Assert.Contains("bind address", result.FailureMessage, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(3601)]
    public void Out_of_range_poll_is_rejected(int seconds)
    {
        Assert.True(Validator.Validate(null, new MirrorOptions { PollSeconds = seconds }).Failed);
    }

    [Fact]
    public void Blank_context_or_target_is_rejected()
    {
        Assert.True(Validator.Validate(null, new MirrorOptions { Context = " " }).Failed);
        Assert.True(Validator.Validate(null, new MirrorOptions { SshTarget = "" }).Failed);
    }

    [Fact]
    public void Identity_mapping_and_boundary_ports_are_valid()
    {
        var options = new MirrorOptions { Maps = { ["5432"] = "5432", ["1"] = "65535", ["65535"] = "1" } };

        Assert.True(Validator.Validate(null, options).Succeeded);
    }

    [Theory]
    [InlineData("", "5432")]
    [InlineData("5432", null)]
    [InlineData("5432", "")]
    [InlineData("05432", "15432")]
    [InlineData("5432", "015432")]
    [InlineData("0", "15432")]
    [InlineData("5432", "65536")]
    [InlineData("+5432", "15432")]
    [InlineData("5432", " 15432")]
    [InlineData("5432", "15432\0")]
    [InlineData("5432", "15432:25432")]
    public void Invalid_mapping_is_identified(string remote, string? local)
    {
        var result = Validator.Validate(null, new MirrorOptions { Maps = { [remote] = local! } });

        Assert.True(result.Failed);
        Assert.Contains($"'{remote}:{local}'", result.FailureMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void Duplicate_explicit_local_port_is_rejected()
    {
        var options = new MirrorOptions { Maps = { ["5432"] = "15432", ["8080"] = "15432" } };
        var result = Validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains("remote ports 5432 and 8080 both use local port 15432", result.FailureMessage, StringComparison.Ordinal);
    }
}
