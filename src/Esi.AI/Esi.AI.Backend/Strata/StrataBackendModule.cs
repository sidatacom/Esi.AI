using Esi.AI.Backend.Abstractions;
using Esi.AI.Backend;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Esi.AI.Backend.Strata;

/// <summary>Registers the upstream Strata Docker runtime.</summary>
public sealed class StrataBackendModule : IBackendModule
{
    /// <inheritdoc />
    public BackendVariantDescriptor Descriptor { get; } = StrataDockerRuntime.RuntimeDescriptor;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IDockerContainerHost, DockerContainerHost>();
        services.AddSingleton<IBackendRuntime>(serviceProvider =>
            new StrataDockerRuntime(serviceProvider.GetRequiredService<IDockerContainerHost>()));
    }
}

/// <summary>Registers the NVIDIA/CUDA Strata Docker runtime variant.</summary>
public sealed class StrataNvidiaBackendModule : IBackendModule
{
    /// <inheritdoc />
    public BackendVariantDescriptor Descriptor { get; } = StrataDockerRuntime.NvidiaRuntimeDescriptor;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IDockerContainerHost, DockerContainerHost>();
        services.AddSingleton<IBackendRuntime>(serviceProvider =>
            new StrataDockerRuntime(
                Descriptor,
                serviceProvider.GetRequiredService<IDockerContainerHost>()));
    }
}
