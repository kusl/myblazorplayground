using MyBlazorPlayground.Data.Bridge;

namespace MyBlazorPlayground.Web.Bridge;

internal static class BridgeRegistration
{
    public static IServiceCollection AddBridge(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<BridgeOptions>()
            .Bind(configuration.GetSection(BridgeOptions.SectionName))
            .Validate(bridge => bridge.IsValid(), "Bridge limits are out of range.")
            .ValidateOnStart();
        services.AddSingleton<BridgeStore>();
        services.AddSingleton<IBridgeRelay>(provider => provider.GetRequiredService<BridgeStore>());
        services.AddSingleton<BridgeUploads>();
        services.AddCors(cors => cors.AddPolicy(BridgeEndpoints.CorsPolicy, policy => policy
            .AllowAnyOrigin()
            .WithMethods(HttpMethods.Get, HttpMethods.Head, HttpMethods.Post)
            .WithHeaders("Content-Type")
            .WithExposedHeaders("Retry-After")
            .SetPreflightMaxAge(TimeSpan.FromHours(2))));
        return services;
    }
}
