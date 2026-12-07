namespace ControlTower.Services;

// LPG Gas Leak Yard - ported from the standalone GasSentry project.
// Config: "GasLeak" section (Database, Tags, ValveCommands) + shared "KepwareOpcUa" connection.
public static class GasLeakModule
{
    public static IServiceCollection AddGasLeakModule(this IServiceCollection services)
    {
        services.AddSingleton<GasLeakStateStore>();
        services.AddSingleton<GasLeakAlertRepository>();
        services.AddSingleton<GasLeakAlertMonitor>();
        // Registered as both a singleton (GasLeakController injects it directly to send valve
        // commands) and a hosted service (so it registers its tags with the OPC UA connection) -
        // same dual-registration pattern the original project used for its MqttClientService.
        services.AddKepwareOpcUa();
        services.AddSingleton<GasLeakOpcUaFeed>();
        services.AddHostedService(sp => sp.GetRequiredService<GasLeakOpcUaFeed>());
        return services;
    }
}
