using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Esi.AI.Module.Avatar;

/// <summary>
/// Registers the Avatar module services.
/// </summary>
public static class AvatarModuleExtensions
{
    /// <summary>
    /// Adds Avatar conversation services and configuration.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configuration">The application configuration.</param>
    /// <returns>The service collection.</returns>
    public static IServiceCollection AddAvatarModule(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.Configure<AvatarOptions>(
            configuration.GetSection(AvatarOptions.SectionName));
        services.AddHttpClient<IAvatarConversationService, AvatarConversationService>(
            client =>
            {
                client.Timeout = TimeSpan.FromSeconds(45);
            });

        return services;
    }
}
