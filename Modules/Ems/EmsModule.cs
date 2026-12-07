namespace ControlTower.Services;

// EMS Renewable: live solar (Kepware OPC UA, 2 feeder meters) with a daily 00:15 baseline + hourly chart
// point logged to the DB, and the manually entered monthly "Other Power Source" figures.
// Config: "Ems" section (Database, Tags) + shared "KepwareOpcUa" connection.
public static class EmsModule
{
    public static IServiceCollection AddEmsModule(this IServiceCollection services)
    {
        services.AddSingleton<EmsSolarStateStore>();
        services.AddSingleton<EmsSolarDataRepository>();
        services.AddSingleton<EmsOtherPowerSourceRepository>();
        services.AddKepwareOpcUa();
        services.AddHostedService<EmsSolarOpcUaFeed>();
        return services;
    }
}
