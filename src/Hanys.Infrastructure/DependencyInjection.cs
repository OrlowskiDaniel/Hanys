using Microsoft.Extensions.DependencyInjection;

namespace Hanys.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services)
    {
        services.AddHttpClient();
        return services;
    }
}
