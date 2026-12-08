using System.Globalization;
using System.Text;
using System.Text.Json;
using DockerPortMirror.Diagnostics;
using DockerPortMirror.Docker;
using DockerPortMirror.Mirroring;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace DockerPortMirror.Cli;

/// <summary>Discovers and prints the planned forwards without starting any tunnels.</summary>
internal sealed class MirrorPreview
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly DockerContextResolver _resolver;
    private readonly IPublishedPortSource _source;
    private readonly MirrorOptions _options;

    public MirrorPreview(DockerContextResolver resolver, IPublishedPortSource source, IOptions<MirrorOptions> options)
    {
        _resolver = resolver;
        _source = source;
        _options = options.Value;
    }

    public static async Task<int> RunAsync(
        MirrorCommandLine commandLine,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken,
        Action<IServiceCollection>? configureServices = null)
    {
        ArgumentNullException.ThrowIfNull(commandLine);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        var verbose = commandLine.Verbose;
        string plan;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var configuration = new ConfigurationManager();
            configuration.AddMirrorConfiguration(commandLine);
            verbose = configuration.GetValue<bool>(nameof(MirrorOptions.Verbose));

            var services = new ServiceCollection();
            services.AddLogging(logging => logging.AddMirrorConsole(verbose, standardErrorOnly: true));
            services.AddMirrorDiscovery(configuration);
            services.AddSingleton<MirrorPreview>();
            configureServices?.Invoke(services);

            await using (var provider = services.BuildServiceProvider())
            {
                var preview = provider.GetRequiredService<MirrorPreview>();
                plan = await preview.CreatePlanAsync(commandLine.Json, cancellationToken).ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await error.WriteLineAsync("ERROR: Preview cancelled.").ConfigureAwait(false);
            return 1;
        }
        catch (OptionsValidationException ex)
        {
            await error.WriteLineAsync($"ERROR: {string.Join(" ", ex.Failures)}").ConfigureAwait(false);
            return 1;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or FormatException
            || ex is InvalidOperationException { Source: "Microsoft.Extensions.Configuration.Binder" })
        {
            await error.WriteLineAsync($"ERROR: Invalid configuration. {ex.Message}").ConfigureAwait(false);
            return 1;
        }
        catch (DockerPortMirrorException ex)
        {
            await error.WriteLineAsync($"ERROR: {ex.Message}").ConfigureAwait(false);
            return 1;
        }
#pragma warning disable CA1031 // Report unexpected discovery failures without writing a plan.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            await error.WriteLineAsync($"ERROR: {(verbose ? ex.ToString() : ex.Message)}").ConfigureAwait(false);
            return 1;
        }

        await output.WriteLineAsync(plan).ConfigureAwait(false);
        return 0;
    }

    private async Task<string> CreatePlanAsync(bool json, CancellationToken cancellationToken)
    {
        var endpoint = await _resolver.ResolveAsync(cancellationToken).ConfigureAwait(false);
        var ports = await _source.GetPublishedPortsAsync(cancellationToken).ConfigureAwait(false);
        var tunnels = TunnelSpec.FromPublishedPorts(ports, _options.BindAddress, _options.Maps)
            .OrderBy(tunnel => tunnel.LocalPort)
            .Select(tunnel => new PlannedTunnel(
                FormattableString.Invariant($"{tunnel.BindAddress}:{tunnel.LocalPort}"),
                FormattableString.Invariant($"{tunnel.RemoteHost}:{tunnel.RemotePort}")))
            .ToArray();
        var plan = new Plan(endpoint.Context, endpoint.SshTarget.Destination, tunnels);
        return json ? JsonSerializer.Serialize(plan, JsonOptions) : FormatHuman(plan);
    }

    private static string FormatHuman(Plan plan)
    {
        var text = new StringBuilder()
            .AppendLine(CultureInfo.InvariantCulture, $"Docker context: {plan.Context}")
            .Append(CultureInfo.InvariantCulture, $"SSH target: {plan.SshTarget}");
        if (plan.Tunnels.Length == 0)
            text.AppendLine().Append("No tunnels planned.");
        else
            foreach (var tunnel in plan.Tunnels)
                text.AppendLine().Append(CultureInfo.InvariantCulture, $"  {tunnel.LocalBind} -> {plan.SshTarget} -> {tunnel.RemoteAddress}");
        return text.ToString();
    }

    private sealed record Plan(string Context, string SshTarget, PlannedTunnel[] Tunnels);

    private sealed record PlannedTunnel(string LocalBind, string RemoteAddress);
}
