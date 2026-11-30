using DockerPortMirror.Cli;
using DockerPortMirror.Dashboard;
using DockerPortMirror.Docker;
using DockerPortMirror.Mirroring;
using DockerPortMirror.Ssh;
using Spectre.Console.Testing;

namespace DockerPortMirror.Tests.Dashboard;

public sealed class PortMappingDashboardTests
{
    [Fact]
    public void Mapped_port_shows_distinct_local_and_remote_endpoints()
    {
        using var console = new TestConsole().Width(90).Height(40).SupportsUnicode(true);
        var endpoint = new DockerEndpoint("remote", "ssh://me@dockerhost", new SshTarget("me@dockerhost"));
        var status = new PortStatus(15432, "postgres", "127.0.0.1:5432", "me@dockerhost", PortState.Open, null, null);
        var snapshot = new MirrorSnapshot(endpoint, true, null, [status]);

        console.Write(DashboardView.Render(new MirrorOptions(), snapshot, [], DateTimeOffset.UnixEpoch, console.Profile,
            new DashboardPunchline("Remote Docker, local ports.", "Aspire on Windows, Docker on the Mac.")));

        Assert.Matches(@"postgres\s+localhost:15432\s+127\.0\.0\.1:5432\s+● open", console.Output);
    }
}
