using Esi.AI.Backend.Abstractions;
using Esi.AI.Backend;
using Esi.AI.Backend.Vllm.Cuda12;
using Esi.AI.Backend.Vllm.Xpu;
using Esi.AI.Backend.Strata;
using Microsoft.Extensions.DependencyInjection;

namespace Esi.AI.Studio.Services;

/// <summary>Registers the backend modules shipped with Esi.AI Studio.</summary>
public static class BackendModuleRegistrationExtensions
{
    /// <summary>Registers every packaged inference backend and the shared runtime resolver.</summary>
    /// <param name="services">The service collection to update.</param>
    /// <returns>The original service collection.</returns>
    public static IServiceCollection AddEsiAiBackendModules(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddBackendModule(new LlamaCuda12DockerBackendModule());
        services.AddBackendModule(new LlamaSyclDockerBackendModule());
        services.AddBackendModule(new LlamaVulkanDockerBackendModule());
        services.AddBackendModule(new OpenVinoDockerBackendModule());
        services.AddBackendModule(new VllmCuda12BackendModule());
        services.AddBackendModule(new VllmXpuBackendModule());
        services.AddBackendModule(new StrataBackendModule());
        return services;
    }
}