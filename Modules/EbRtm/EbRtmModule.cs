namespace ControlTower.Services;

// EB (Electricity Board) 33KV Real Time Monitoring - own state / loggers, deliberately kept
// separate from Fire Hydrant/Gas Leak's services and DB tables; live values from Kepware over the
// shared OPC UA connection.
// Config: "EbRtm" section (Database, MaxDemandLimitKva, LogIntervalMinutes, Tags, Meters, Alerts) + shared
// "KepwareOpcUa" connection + "ShiftConfiguration" (energy consumption per shift).
public static class EbRtmModule
{
    public static IServiceCollection AddEbRtmModule(this IServiceCollection services)
    {
        services.AddSingleton<EbRtmStateStore>();
        services.AddSingleton<EbRtmReadingRepository>();
        services.AddSingleton<EbRtmReadingLogger>();
        services.AddSingleton<EbRtmPowerFailureRepository>();
        services.AddSingleton<EbRtmPowerFailureMonitor>();
        services.AddSingleton<EbRtmAlertRepository>();
        services.AddSingleton<EbRtmAlertMonitor>();
        services.AddSingleton<EbRtmEnergyCalculator>();
        services.AddKepwareOpcUa();
        services.AddHostedService<EbRtmOpcUaFeed>();
        return services;
    }
}
