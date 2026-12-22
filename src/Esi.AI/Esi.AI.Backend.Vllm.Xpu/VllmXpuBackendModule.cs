using Esi.AI.Backend.Abstractions;
using Esi.AI.Backend;
using Esi.AI.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Esi.AI.Backend.Vllm.Xpu;

/// <summary>Registers the standalone vLLM Intel XPU backend.</summary>
public sealed class VllmXpuBackendModule : IBackendModule
{
    /// <inheritdoc />
    public BackendVariantDescriptor Descriptor { get; } = new(
        "vllm.xpu",
        ConfigurationBackend.Vllm,
        "vLLM Intel XPU",
        "vLLM",
        "XPU");

    /// <inheritdoc />
    public void AddServices(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IDockerContainerHost, DockerContainerHost>();
        services.AddSingleton<IBackendRuntime>(serviceProvider =>
            new VllmXpuRuntime(serviceProvider.GetRequiredService<IDockerContainerHost>()));
    }
}
