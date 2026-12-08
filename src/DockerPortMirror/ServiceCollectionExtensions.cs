using DockerPortMirror.Cli;
using DockerPortMirror.Docker;
using DockerPortMirror.Mirroring;
using DockerPortMirror.Processes;
using DockerPortMirror.Ssh;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace DockerPortMirror;

internal static class ServiceCollectionExtensions
{
    /// <summary>Registers the shared configuration and discovery services without any tunnel or hosted services.</summary>
    public static OptionsBuilder<MirrorOptions> AddMirrorDiscovery(this IServiceCollection services, IConfiguration configuration)
    {
        var maps = configuration.GetSection(nameof(MirrorOptions.Maps));
        var options = services.AddOptions<MirrorOptions>()
            .Bind(configuration)
            .Configure(options =>
            {
                // The binder can skip a dictionary entry with children but no scalar value. Keep it for validation.
                foreach (var entry in maps.GetChildren())
                    options.Maps.TryAdd(entry.Key, entry.Value ?? "");
            })
            .Validate(_ => maps.Value is null, "Maps must be a dictionary of remote ports to local ports.");
        services.AddSingleton<IValidateOptions<MirrorOptions>, MirrorOptionsValidator>();
        services.AddProcesses();
        services.AddSingleton<DockerContextResolver>();
        services.AddSingleton<IPublishedPortSource, DockerCliPortSource>();
        return options;
    }

    /// <summary>Registers the whole tool. A new port source or transport replaces one registration here.</summary>
    public static IServiceCollection AddDockerPortMirror(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddMirrorDiscovery(configuration).ValidateOnStart();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<ITunnelFactory, OpenSshTunnelFactory>();

        services.AddSingleton<MirrorStatus>();
        services.AddSingleton<TunnelReconciler>();
        services.AddSingleton<MirrorWorker>();
        services.AddHostedService(provider => provider.GetRequiredService<MirrorWorker>());
        return services;
    }
}
