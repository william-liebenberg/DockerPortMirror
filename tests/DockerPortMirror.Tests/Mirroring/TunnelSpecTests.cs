using System.Net;
using DockerPortMirror.Mirroring;

namespace DockerPortMirror.Tests.Mirroring;

public sealed class TunnelSpecTests
{
    private static PublishedPort Port(string ip, int port) => new(IPAddress.Parse(ip), port);

    [Theory]
    [InlineData("0.0.0.0", "127.0.0.1")]
    [InlineData("::", "127.0.0.1")]
    [InlineData("127.0.0.1", "127.0.0.1")]
    [InlineData("192.168.1.5", "192.168.1.5")]
    [InlineData("::1", "::1")]
    public void Remote_address_is_loopback_only_for_any(string hostIp, string expected)
    {
        Assert.Equal(IPAddress.Parse(expected), Port(hostIp, 80).RemoteAddress);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(65536)]
    public void Published_port_must_be_in_range(int port)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new PublishedPort(IPAddress.Any, port));
    }

    [Fact]
    public void Same_port_on_ipv4_and_ipv6_gives_one_tunnel()
    {
        var specs = TunnelSpec.FromPublishedPorts([Port("0.0.0.0", 5432), Port("::", 5432)], "127.0.0.1");

        Assert.Equal([new TunnelSpec("127.0.0.1", 5432, IPAddress.Loopback, 5432)], specs);
    }

    [Fact]
    public void Any_binding_is_preferred_over_a_specific_address()
    {
        var specs = TunnelSpec.FromPublishedPorts([Port("192.168.1.5", 80), Port("::", 80)], "localhost");

        Assert.Equal([new TunnelSpec("localhost", 80, IPAddress.Loopback, 80)], specs);
    }

    [Fact]
    public void Specific_address_is_forwarded_to()
    {
        var specs = TunnelSpec.FromPublishedPorts([Port("192.168.1.5", 80)], "127.0.0.1");

        var spec = Assert.Single(specs);
        Assert.Equal(IPAddress.Parse("192.168.1.5"), spec.RemoteAddress);
        Assert.Equal("192.168.1.5", spec.RemoteHost);
    }

    [Fact]
    public void Ipv6_remote_host_is_bracketed()
    {
        var spec = Assert.Single(TunnelSpec.FromPublishedPorts([Port("::1", 9000)], "127.0.0.1"));

        Assert.Equal("[::1]", spec.RemoteHost);
    }

    [Fact]
    public void Mappings_change_only_the_local_port_of_published_host_ports()
    {
        var specs = TunnelSpec.FromPublishedPorts(
            [Port("0.0.0.0", 5432), Port("::", 5432), Port("192.168.1.5", 8080), Port("::1", 15432)],
            "localhost",
            new Dictionary<string, string> { ["5432"] = "15432", ["8080"] = "18080", ["9000"] = "19000" });

        Assert.Equal(
            [
                new TunnelSpec("localhost", 15432, IPAddress.Loopback, 5432),
                new TunnelSpec("localhost", 18080, IPAddress.Parse("192.168.1.5"), 8080),
                new TunnelSpec("localhost", 15432, IPAddress.IPv6Loopback, 15432),
            ],
            specs.OrderBy(spec => spec.RemotePort));
    }
}
