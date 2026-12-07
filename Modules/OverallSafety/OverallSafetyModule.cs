namespace ControlTower.Services;

// Dashboards > Overall Safety Monitoring - port of the ThingWorx Safety project
// (RE_OverallLayout_MU + RE_SafetyHelper_TH). Config: "OverallSafety" section + the shared
// "KepwareOpcUa" connection. Read-only: no database, no OPC UA writes.
public static class OverallSafetyModule
{
    public static IServiceCollection AddOverallSafetyModule(this IServiceCollection services)
    {
        services.AddSingleton<OverallSafetyTagStore>();
        services.AddSingleton<OverallSafetyService>();
        services.AddKepwareOpcUa();
        services.AddHostedService<OverallSafetyOpcUaFeed>();
        return services;
    }
}
