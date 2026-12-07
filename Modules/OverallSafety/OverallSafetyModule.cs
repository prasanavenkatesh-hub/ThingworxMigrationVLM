namespace ControlTower.Services;

// Dashboards > Overall Safety Monitoring - port of the ThingWorx Safety project
// (RE_OverallLayout_MU + RE_SafetyHelper_TH). Config: "OverallSafety" section + shared "Mqtt"
// broker. Read-only: no database, no MQTT publishing.
public static class OverallSafetyModule
{
    public static IServiceCollection AddOverallSafetyModule(this IServiceCollection services)
    {
        services.AddSingleton<OverallSafetyTagStore>();
        services.AddSingleton<OverallSafetyService>();
        services.AddHostedService<OverallSafetyMqttBackgroundService>();
        return services;
    }
}
