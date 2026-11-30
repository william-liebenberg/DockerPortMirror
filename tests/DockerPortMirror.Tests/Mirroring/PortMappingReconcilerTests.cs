using System.Net;
using DockerPortMirror.Cli;
using DockerPortMirror.Diagnostics;
using DockerPortMirror.Mirroring;
using DockerPortMirror.Tests.Fakes;
using Microsoft.Extensions.Options;

namespace DockerPortMirror.Tests.Mirroring;

public sealed class PortMappingReconcilerTests
{
    [Fact]
    public async Task Mapped_forward_preserves_lifecycle_and_container_attribution()
    {
        var factory = new FakeTunnelFactory();
        var logger = new RecordingLogger<TunnelReconciler>();
        var status = new MirrorStatus();
        var options = Options.Create(new MirrorOptions { Maps = { ["5432"] = "15432" } });
        await using var reconciler = new TunnelReconciler(factory, new ManualTimeProvider(), options, status, logger);
        var token = TestContext.Current.CancellationToken;
        var web = new PublishedPort(IPAddress.Any, 8080, "web");
        var database = new PublishedPort(IPAddress.Any, 5432, "postgres");

        await reconciler.ReconcileAsync(new HashSet<PublishedPort> { web }, token);
        Assert.Equal(8080, Assert.Single(factory.Attempts).LocalPort);
        await reconciler.ReconcileAsync(new HashSet<PublishedPort> { web, database }, token);
        await reconciler.ReconcileAsync(new HashSet<PublishedPort> { web, database }, token);

        var mapped = factory.Opened.Single(tunnel => tunnel.Spec.RemotePort == 5432);
        Assert.Equal(new TunnelSpec("127.0.0.1", 15432, IPAddress.Loopback, 5432), mapped.Spec);
        Assert.Equal(2, factory.Attempts.Count);
        Assert.Contains(new PortStatus(15432, "postgres", "127.0.0.1:5432", "fakehost", PortState.Open, null, null), status.Snapshot().Ports);
        Assert.Contains(logger.Records, record => record.EventId.Id == Log.TunnelOpenedId && record.Message == " ➕ localhost:15432 ➡️ fakehost ➡️ 127.0.0.1:5432 (postgres)");

        await reconciler.ReconcileAsync(new HashSet<PublishedPort> { web }, token);

        Assert.True(mapped.IsDisposed);
        Assert.Equal(8080, Assert.Single(reconciler.OpenTunnels).RemotePort);
        Assert.Equal(2, factory.Attempts.Count);
        Assert.Contains(logger.Records, record => record.EventId.Id == Log.TunnelClosedId && record.Message == " ➖ localhost:15432 (postgres)");
    }

    [Fact]
    public async Task Mapped_and_unmapped_forwards_with_the_same_local_port_are_attempted_and_retried()
    {
        var factory = new FakeTunnelFactory();
        factory.Failures[15432] = "bind: Address already in use";
        var time = new ManualTimeProvider();
        var logger = new RecordingLogger<TunnelReconciler>();
        var status = new MirrorStatus();
        var options = Options.Create(new MirrorOptions { Maps = { ["5432"] = "15432" } });
        await using var reconciler = new TunnelReconciler(factory, time, options, status, logger);
        var token = TestContext.Current.CancellationToken;
        var database = new PublishedPort(IPAddress.Any, 5432, "postgres");
        HashSet<PublishedPort> ports = [database, new(IPAddress.Any, 15432, "other")];

        await reconciler.ReconcileAsync(ports, token);
        await reconciler.ReconcileAsync(ports, token);

        Assert.Equal([5432, 15432], factory.Attempts.Select(spec => spec.RemotePort).Order());
        Assert.All(factory.Attempts, spec => Assert.Equal(15432, spec.LocalPort));
        Assert.Contains(logger.Records, record => record.EventId.Id == Log.TunnelFailedId
            && record.Message.StartsWith(" ! localhost:15432 (postgres) failed: bind: Address already in use", StringComparison.Ordinal));
        Assert.Contains(new PortStatus(15432, "postgres", "127.0.0.1:5432", "", PortState.Retrying,
            "bind: Address already in use", time.GetUtcNow() + TimeSpan.FromSeconds(1)), status.Snapshot().Ports);

        factory.Failures.Clear();
        time.Advance(TimeSpan.FromSeconds(1));
        await reconciler.ReconcileAsync(new HashSet<PublishedPort> { database }, token);

        Assert.Equal(3, factory.Attempts.Count);
        Assert.Equal(5432, Assert.Single(reconciler.OpenTunnels).RemotePort);
    }
}
