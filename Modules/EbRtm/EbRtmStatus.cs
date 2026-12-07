using System.Text.Json;

namespace ControlTower.Models;

// Live snapshot for the EB (Electricity Board) 33KV Real Time Monitoring dashboard, built from
// the Kepware tags in EbRtm:Tags (read over OPC UA) for a single incomer meter (VLM_EMS.Meter4_SID7).
public class EbRtmStatus
{
    public bool Connected { get; set; }
    public long LastUpdated { get; set; }

    public double AvgVoltage { get; set; }         // kV
    public double AvgCurrent { get; set; }         // A
    public double Frequency { get; set; }          // Hz
    public double ActivePower { get; set; }        // kW
    public double PowerFactorSigned { get; set; }  // PF
    public double MaxDemand { get; set; }          // kVA
    public double PresentDemand { get; set; }      // kVA
    public double RealEnergyIntoLoad { get; set; } // cumulative kWh totalizer register

    public double MaxDemandLimitKva { get; set; }

    // AvgVoltage < 0 is treated as an ongoing power failure (per the tag sheet's rule).
    public bool PowerFailureActive { get; set; }
    public double PowerFailureCurrentDurationSeconds { get; set; } // 0 while not currently failing
    public int PowerFailureCountToday { get; set; }
}

// Kepware tag ids of the incomer meter (appsettings "EbRtm:Tags").
public class EbRtmTagSettings
{
    public string AvgVoltage { get; set; } = "";      // V
    public string AvgCurrent { get; set; } = "";      // A
    public string Frequency { get; set; } = "";       // Hz
    public string ActivePower { get; set; } = "";     // W
    public string PowerFactor { get; set; } = "";     // signed PF
    public string MaxDemand { get; set; } = "";       // VA
    public string PresentDemand { get; set; } = "";   // VA
    public string RealEnergy { get; set; } = "";      // cumulative totalizer

    public IEnumerable<string> All() => new[] { AvgVoltage, AvgCurrent, Frequency, ActivePower, PowerFactor, MaxDemand, PresentDemand, RealEnergy };
}

// One Kepware batch (id / v / q / t, as the former "vlmEnergyMonitoring" MQTT message), filled by
// EbRtmOpcUaFeed. V is a JsonElement: a Bad-quality tag has "" (as the MQTT agent sent it).
public class KepwareEbRtmValue
{
    public string Id { get; set; } = "";
    public JsonElement V { get; set; }
    public bool Q { get; set; }
    public long T { get; set; }
}

public class KepwareEbRtmPayload
{
    public long Timestamp { get; set; }
    public List<KepwareEbRtmValue> Values { get; set; } = new();
}
