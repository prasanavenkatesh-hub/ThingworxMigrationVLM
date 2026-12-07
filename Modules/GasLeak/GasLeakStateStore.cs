using ControlTower.Models;

namespace ControlTower.Services;

// Thread-safe holder for the latest LPG Gas Leak Yard snapshot, built from the Kepware tags in
// GasLeak:Tags by GasLeakOpcUaFeed and read by GasLeakController.
// Mirrors FireHydrantStateStore's shape/locking pattern.
public class GasLeakStateStore
{
    private readonly object _lock = new();
    private GasLeakStatus _status = CreateDefault();
    private readonly GasLeakTagSettings _tags;

    // Server clock time (UTC) the last Kepware batch was processed - used by the header Kepware
    // indicator to judge whether data is actually flowing, independent of Kepware's clock.
    private DateTime? _lastReceivedUtc;

    public DateTime? LastReceivedUtc
    {
        get { lock (_lock) { return _lastReceivedUtc; } }
    }

    // Tags whose quality is checked to compute TagQualityAlert - "did any tag we currently map
    // report q:false in the last batch?", recomputed fresh every message (not accumulated).
    // (= every tag in GasLeak:Tags; add the 4 valve-open-status tags there once known.)
    private readonly HashSet<string> MappedTagIds;

    public GasLeakStateStore(IConfiguration config)
    {
        _tags = config.GetSection("GasLeak:Tags").Get<GasLeakTagSettings>() ?? new GasLeakTagSettings();
        MappedTagIds = _tags.All().Where(t => !string.IsNullOrWhiteSpace(t)).ToHashSet(StringComparer.Ordinal);
    }

    public GasLeakTagSettings Tags => _tags;

    public GasLeakStatus GetStatus()
    {
        lock (_lock)
        {
            return _status;
        }
    }

    public void SetConnected(bool connected)
    {
        lock (_lock)
        {
            _status.Connected = connected;
        }
    }

    public void UpdateFromPayload(KepwareGasLeakPayload payload)
    {
        lock (_lock)
        {
            var s = _status;
            var anyMappedTagHadBadQuality = false;

            foreach (var tag in payload.Values)
            {
                if (MappedTagIds.Contains(tag.Id) && !tag.Q)
                    anyMappedTagHadBadQuality = true;

                if (string.IsNullOrEmpty(tag.Id)) continue;

                if (tag.Id == _tags.Lot1)
                {
                    if (KepwareValueParser.TryParseDouble(tag.V, out var lot1)) ApplyZone(s.Lot1, lot1);
                }
                else if (tag.Id == _tags.Lot2)
                {
                    if (KepwareValueParser.TryParseDouble(tag.V, out var lot2)) ApplyZone(s.Lot2, lot2);
                }
                // The sprinkler pressure tag reports a raw value 100x the actual bar
                // reading (e.g. 747 -> 7.47 bar) - same convention as the Fire Hydrant gauges.
                else if (tag.Id == _tags.SprinklerPressure)
                {
                    if (KepwareValueParser.TryParseDouble(tag.V, out var pressure)) s.SprinklerPressure = Math.Round(pressure / 100.0, 2);
                }
                else
                {
                    // GasLeak:Tags:PaintShop2 = status row name ("HWG - 3", "PTCED - 2 Heat up", ...) -> tag.
                    foreach (var (pointName, tagId) in _tags.PaintShop2)
                        if (tag.Id == tagId) SetHealthy(s.PaintShop2, pointName, tag.V);
                }

                // TODO: valve-open-status tags for Lot1/Lot2/PaintShop1/PaintShop2 aren't
                // known yet (see original GasSentry appsettings.json's REPLACE_WITH_* keys).
                // Add them to GasLeak:Tags and here once Kepware's real tag ids are confirmed;
                // until then each zone's ValveOpen stays at its CreateDefault() value (true).
            }

            s.TagQualityAlert = anyMappedTagHadBadQuality;
            s.Connected = true;
            s.LastUpdated = payload.Timestamp;
            _lastReceivedUtc = DateTime.UtcNow;
        }
    }

    // Mirrors the source ThingWorx Thing's blinkShapes bands exactly: <=20 green, 20-40
    // yellow, >40 red. Alert (used for the "Danger"/"Normal" badge) is true only in the red band.
    private static void ApplyZone(GasLeakZoneDto zone, double value)
    {
        zone.Value = value;
        zone.Band = value <= 20 ? "green" : value <= 40 ? "yellow" : "red";
        zone.Alert = value > 40;
    }

    private static void SetHealthy(GasLeakPaintShopDto shop, string pointName, System.Text.Json.JsonElement v)
    {
        if (!KepwareValueParser.TryParseBool(v, out var healthy)) return;
        var point = shop.Points.FirstOrDefault(p => p.Name == pointName);
        if (point != null) point.Status = healthy ? "green" : "red";
    }

    // Mirrors GasLeakState.Snapshot()'s point layout from the original GasSentry project: of
    // Paint Shop 2's 7 status rows, only these 4 are live-wired; VPC-2 and Liquid Line-3/4 are
    // statically green (no tag). All of Paint Shop 1's 7 rows are unbound (always grey).
    private static GasLeakStatus CreateDefault() => new()
    {
        Lot1 = new GasLeakZoneDto { Id = "lot1", Label = "Lot 1", ValveOpen = true },
        Lot2 = new GasLeakZoneDto { Id = "lot2", Label = "Lot 2", ValveOpen = true },
        PaintShop1 = new GasLeakPaintShopDto
        {
            ValveOpen = true,
            Points =
            [
                new() { Name = "VPC - 1", Status = "grey" },
                new() { Name = "HWG - 1", Status = "grey" },
                new() { Name = "HWG - 2", Status = "grey" },
                new() { Name = "PTCED - 1 Heat up", Status = "grey" },
                new() { Name = "PTCED - 1 Hold up", Status = "grey" },
                new() { Name = "Liquid Line - 1", Status = "grey" },
                new() { Name = "Liquid Line - 2", Status = "grey" }
            ]
        },
        PaintShop2 = new GasLeakPaintShopDto
        {
            ValveOpen = true,
            Points =
            [
                new() { Name = "VPC - 2", Status = "green" },
                new() { Name = "HWG - 3", Status = "green" },
                new() { Name = "HWG - 4", Status = "green" },
                new() { Name = "PTCED - 2 Heat up", Status = "green" },
                new() { Name = "PTCED - 2 Hold up", Status = "green" },
                new() { Name = "Liquid Line - 3", Status = "green" },
                new() { Name = "Liquid Line - 4", Status = "green" }
            ]
        }
    };
}
