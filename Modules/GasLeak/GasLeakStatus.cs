using System.Text.Json;

namespace ControlTower.Models;

// One "zone" (Lot 1 / Lot 2) driven by a numeric leak-sensor reading, banded exactly like the
// source ThingWorx Thing's blinkShapes service: <=20 Normal (green), 20-40 Warning (yellow),
// >40 Danger (red). The siren blinks continuously regardless of band - blinkShapes toggles
// blinkGreen/blinkYellow/blinkRed every second, not just when in the red band.
public class GasLeakZoneDto
{
    public string Id { get; set; } = "";        // "lot1" / "lot2"
    public string Label { get; set; } = "";     // "Lot 1" / "Lot 2"
    public double Value { get; set; }           // raw tag reading
    public string Band { get; set; } = "green"; // "green" | "yellow" | "red"
    public bool Alert { get; set; }             // true only in the red (Danger) band
    public bool ValveOpen { get; set; } = true;
}

public class GasLeakPointDto
{
    public string Name { get; set; } = "";
    public string Status { get; set; } = "grey"; // "green" | "red" | "grey" (not live-wired)
}

public class GasLeakPaintShopDto
{
    public bool ValveOpen { get; set; } = true;
    public List<GasLeakPointDto> Points { get; set; } = new();
}

public class GasLeakStatus
{
    public bool Connected { get; set; }
    public long LastUpdated { get; set; }
    public double SprinklerPressure { get; set; } = 8.0;
    public bool TagQualityAlert { get; set; }
    public GasLeakZoneDto Lot1 { get; set; } = new() { Id = "lot1", Label = "Lot 1" };
    public GasLeakZoneDto Lot2 { get; set; } = new() { Id = "lot2", Label = "Lot 2" };
    public GasLeakPaintShopDto PaintShop1 { get; set; } = new();
    public GasLeakPaintShopDto PaintShop2 { get; set; } = new();
}

// Kepware tag ids (appsettings "GasLeak:Tags"). PaintShop2 = Paint Shop 2 status row name -> its
// "detector healthy" tag.
public class GasLeakTagSettings
{
    public string Lot1 { get; set; } = "";
    public string Lot2 { get; set; } = "";
    public string SprinklerPressure { get; set; } = "";   // raw x100 (747 = 7.47 bar)
    public Dictionary<string, string> PaintShop2 { get; set; } = new();

    public IEnumerable<string> All() => new[] { Lot1, Lot2, SprinklerPressure }.Concat(PaintShop2.Values);
}

// Lot 1 / Lot 2 valve command (appsettings "GasLeak:ValveCommands:lot1" / "lot2"): the Kepware tag
// written over OPC UA and the values for open / close. Empty Tag = button answers "not configured".
public class GasLeakValveCommandSettings
{
    public string Tag { get; set; } = "";
    public string OpenValue { get; set; } = "OPEN";
    public string CloseValue { get; set; } = "CLOSE";
}

// One Kepware batch (id / v / q / t, as the former "VallamGasLeakTopic" MQTT message), filled by
// GasLeakOpcUaFeed. V is a JsonElement: a Bad-quality tag has "" (as the MQTT agent sent it).
public class KepwareGasLeakValue
{
    public string Id { get; set; } = "";
    public JsonElement V { get; set; }
    public bool Q { get; set; }
    public long T { get; set; }
}

public class KepwareGasLeakPayload
{
    public long Timestamp { get; set; }
    public List<KepwareGasLeakValue> Values { get; set; } = new();
}
