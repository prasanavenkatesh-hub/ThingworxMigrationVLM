namespace ControlTower.Models;

public class FireHydrantTankDto
{
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    public double Capacity { get; set; }
    public string Unit { get; set; } = "";
    public double Level { get; set; }
}

public class FireHydrantPumpDto
{
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Line { get; set; } = "";
    public bool Running { get; set; }
    public int Count { get; set; }
}

public class FireHydrantGaugeDto
{
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    public double Value { get; set; }
    public double Max { get; set; }
}

public class FireHydrantPressurePointDto
{
    public string Key { get; set; } = "";
    public double? Value { get; set; }
}

public class FireHydrantStatus
{
    public bool Connected { get; set; }
    public long LastUpdated { get; set; }
    public List<FireHydrantTankDto> Tanks { get; set; } = new();
    public FireHydrantTankDto Diesel { get; set; } = new();
    public List<FireHydrantPumpDto> Pumps { get; set; } = new();
    public List<FireHydrantGaugeDto> Gauges { get; set; } = new();
    public List<FireHydrantPressurePointDto> PressurePoints { get; set; } = new();
}

// Kepware tag ids (appsettings "FireHydrant:Tags"). PumpRoom = tanks / gauges / pumps (the former
// "vlmfirehydrantpumproom" MQTT topic: also drives the pump count / duration loggers);
// OtherLocations = shopfloor pressure point key -> tag (the former "vlmfirehydrantotherlocation").
public class FireHydrantTagSettings
{
    public FireHydrantPumpRoomTags PumpRoom { get; set; } = new();
    public Dictionary<string, string> OtherLocations { get; set; } = new();
}

public class FireHydrantPumpRoomTags
{
    public string WaterTank1 { get; set; } = "";
    public string WaterTank2 { get; set; } = "";
    public string DieselTank { get; set; } = "";
    public string HydrantPressure { get; set; } = "";     // raw x100 (747 = 7.47 bar)
    public string SprinklerPressure { get; set; } = "";   // raw x100
    // pump id (diesel / hmain / hjockey / sjockey / smain) -> its tags
    public Dictionary<string, FireHydrantPumpTags> Pumps { get; set; } = new();

    public IEnumerable<string> All() =>
        new[] { WaterTank1, WaterTank2, DieselTank, HydrantPressure, SprinklerPressure }
            .Concat(Pumps.Values.SelectMany(p => new[] { p.Running, p.Count }));
}

public class FireHydrantPumpTags
{
    public string Running { get; set; } = "";   // non-zero = running
    public string Count { get; set; } = "";     // cumulative start count
}

// One Kepware batch (id / v / q / t, as the former MQTT message), filled by FireHydrantOpcUaFeed.
public class KepwareHydrantValue
{
    public string Id { get; set; } = "";
    public double V { get; set; }
    public bool Q { get; set; }
    public long T { get; set; }
}

public class KepwareHydrantPayload
{
    public long Timestamp { get; set; }
    public List<KepwareHydrantValue> Values { get; set; } = new();
}
