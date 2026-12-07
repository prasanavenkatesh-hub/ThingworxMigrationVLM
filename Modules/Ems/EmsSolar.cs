namespace ControlTower.Models;

// Kepware tag ids of the 2 solar feeder meters (appsettings "Ems:Tags").
public class EmsTagSettings
{
    public string Feeder1ActivePower { get; set; } = "";   // W
    public string Feeder2ActivePower { get; set; } = "";   // W
    public string Feeder1RealEnergy { get; set; } = "";    // cumulative
    public string Feeder2RealEnergy { get; set; } = "";    // cumulative

    public IEnumerable<string> All() => new[] { Feeder1ActivePower, Feeder2ActivePower, Feeder1RealEnergy, Feeder2RealEnergy };
}

// One Kepware batch (id / v / q / t, as the former "vlmsolarlivetag" MQTT message), filled by EmsSolarOpcUaFeed.
public class KepwareEmsValue
{
    public string Id { get; set; } = "";
    public double V { get; set; }
    public bool Q { get; set; }
    public long T { get; set; }
}

public class KepwareEmsPayload
{
    public long Timestamp { get; set; }
    public List<KepwareEmsValue> Values { get; set; } = new();
}
