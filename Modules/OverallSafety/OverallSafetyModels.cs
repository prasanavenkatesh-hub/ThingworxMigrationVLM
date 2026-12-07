using System.Text.Json;

namespace ControlTower.Models;

// ---- Settings ("OverallSafety" section of appsettings.json) -------------------------------------

public class OverallSafetySettings
{
    public OverallSafetyMqttSettings Mqtt { get; set; } = new();
    public int RefreshSeconds { get; set; } = 5;
    // A tag counts as UNKNOWN (no data) when its topic has delivered nothing for this long.
    public int StaleAfterSeconds { get; set; } = 60;
    public OverallSafetyHydrantSettings Hydrant { get; set; } = new();
    public OverallSafetyGasSettings Gas { get; set; } = new();
    // Tag key -> Kepware tag. Areas / Systems refer to tags by key.
    public Dictionary<string, OverallSafetyTagSettings> Tags { get; set; } = new();
    // PlantArea code (as the ThingWorx mashup's PlantArea parameter, e.g. "LPG YARD") -> its tiles.
    public Dictionary<string, List<OverallSafetyTileSettings>> Areas { get; set; } = new();
    public List<OverallSafetySystemSettings> Systems { get; set; } = new();
}

public class OverallSafetyMqttSettings
{
    public string? Host { get; set; }
    public int? Port { get; set; }
    public List<string> Topics { get; set; } = new();
}

// ThingWorx: pressure good when > 5 and < 8 bar (both limits exclusive).
public class OverallSafetyHydrantSettings
{
    public double GoodAboveBar { get; set; } = 5;
    public double GoodBelowBar { get; set; } = 8;
}

// Gas level bad when above this value (the Gas Leak dashboard's red "Danger" band, > 40).
public class OverallSafetyGasSettings
{
    public double BadAbove { get; set; } = 40;
}

public class OverallSafetyTagSettings
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    // Raw value / Divisor = shown value (the pump-room pressure transmitters send bar x 100).
    public double Divisor { get; set; } = 1;
}

// One check over a set of tags: "pressure" (every value inside the hydrant band), "healthy" (every
// boolean true) or "gas" (no value above Gas.BadAbove). No Check / no Tags = no data (grey tile).
public class OverallSafetyCheckSettings
{
    public string? Check { get; set; }
    public List<string> Tags { get; set; } = new();
}

public class OverallSafetyTileSettings : OverallSafetyCheckSettings
{
    public string Type { get; set; } = "";     // hydrant | ecall | extinguisher | lpg | co2 (picture)
    public string? Label { get; set; }
}

public class OverallSafetySystemSettings
{
    public string Type { get; set; } = "";
    public string Label { get; set; } = "";
    // LIVE = every check good. No checks = not connected (red cross, as ThingWorx's hard-coded OffLine).
    public List<OverallSafetyCheckSettings> Live { get; set; } = new();
    // HEALTH = MQTT quality of these tags.
    public List<string> Health { get; set; } = new();
}

// ---- API DTOs ---------------------------------------------------------------------------------

public class OverallSafetyStatusDto
{
    public bool Sample { get; set; }                 // always false here; the frontend's sample data sets it
    public int RefreshSeconds { get; set; }
    public Dictionary<string, List<OverallSafetyTileDto>> Areas { get; set; } = new();
    public List<OverallSafetySystemDto> Systems { get; set; } = new();
    public DateTime? LastReceived { get; set; }      // server-local time of the last MQTT payload
}

public class OverallSafetyTileDto
{
    public string Type { get; set; } = "";
    public string? Label { get; set; }
    public string? Status { get; set; }              // "good" | "bad" | null (no data)
    public string Message { get; set; } = "";
}

public class OverallSafetySystemDto
{
    public string Type { get; set; } = "";
    public string Label { get; set; } = "";
    public string? Live { get; set; }                // "good" | "bad" | "unknown"
    public string? Health { get; set; }              // "good" | "bad" | "unknown"
}

public class OverallSafetyAreaTagDto
{
    public string Name { get; set; } = "";
    public string TagId { get; set; } = "";
    public double? Value { get; set; }
    public string Quality { get; set; } = "UNKNOWN"; // GOOD | BAD | UNKNOWN
    public DateTime? Received { get; set; }          // server-local time the tag last arrived
}

// ---- MQTT payload (Kepware batch JSON) --------------------------------------------------------

public class OverallSafetyMqttPayload
{
    public long Timestamp { get; set; }
    public List<OverallSafetyMqttValue> Values { get; set; } = new();
}

public class OverallSafetyMqttValue
{
    public string Id { get; set; } = "";
    public JsonElement V { get; set; }              // number / bool / "" (bad quality)
    public bool Q { get; set; }
    public long T { get; set; }
}
