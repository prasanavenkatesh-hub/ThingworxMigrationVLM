using ControlTower.Models;

namespace ControlTower.Services;

// Thread-safe holder for the latest Fire Hydrant SCADA snapshot, built from the Kepware tags in
// FireHydrant:Tags (PumpRoom / OtherLocations batches) by FireHydrantOpcUaFeed and read by
// FireHydrantController.
public class FireHydrantStateStore
{
    private readonly object _lock = new();
    private FireHydrantStatus _status = CreateDefault();
    private readonly FireHydrantTagSettings _tags;

    // Server clock time (UTC) the last Kepware batch (either group) was processed - used by the
    // header Kepware indicator to judge whether data is actually flowing, independent of Kepware's clock.
    private DateTime? _lastReceivedUtc;

    public FireHydrantStateStore(IConfiguration config)
    {
        _tags = config.GetSection("FireHydrant:Tags").Get<FireHydrantTagSettings>() ?? new FireHydrantTagSettings();
    }

    public FireHydrantTagSettings Tags => _tags;

    public DateTime? LastReceivedUtc
    {
        get { lock (_lock) { return _lastReceivedUtc; } }
    }

    public FireHydrantStatus GetStatus()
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

    public void UpdateFromPayload(KepwareHydrantPayload payload)
    {
        lock (_lock)
        {
            var byId = new Dictionary<string, double>();
            foreach (var v in payload.Values)
            {
                if (v.Q) byId[v.Id] = v.V;
            }

            var s = _status;

            var t = _tags.PumpRoom;
            if (byId.TryGetValue(t.WaterTank1, out var t1)) s.Tanks[0].Level = t1;
            if (byId.TryGetValue(t.WaterTank2, out var t2)) s.Tanks[1].Level = t2;
            if (byId.TryGetValue(t.DieselTank, out var dt)) s.Diesel.Level = dt;

            // Raw pressure transmitter values are scaled x100 (0-1000 -> 0-10 bar).
            if (byId.TryGetValue(t.HydrantPressure, out var hp)) s.Gauges[0].Value = Math.Round(hp / 100.0, 2);
            if (byId.TryGetValue(t.SprinklerPressure, out var sp)) s.Gauges[1].Value = Math.Round(sp / 100.0, 2);

            foreach (var (pumpId, pumpTags) in t.Pumps)
            {
                SetRunning(s, pumpId, byId, pumpTags.Running);
                SetCount(s, pumpId, byId, pumpTags.Count);
            }

            // Fire Hydrant shopfloor pressure point mirrors the Hydrant Pressure gauge.
            SetPressurePoint(s, "fh", s.Gauges[0].Value);

            s.Connected = true;
            s.LastUpdated = payload.Timestamp;
            _lastReceivedUtc = DateTime.UtcNow;
        }
    }

    public void UpdateFromOtherLocationsPayload(KepwareHydrantPayload payload)
    {
        lock (_lock)
        {
            _lastReceivedUtc = DateTime.UtcNow;
            var byId = new Dictionary<string, double>();
            foreach (var v in payload.Values)
            {
                if (v.Q) byId[v.Id] = v.V;
            }

            var s = _status;

            // FireHydrant:Tags:OtherLocations = pressure point key (ev, g120, machine, ...) -> tag.
            foreach (var (key, tagId) in _tags.OtherLocations)
                if (byId.TryGetValue(tagId, out var value)) SetPressurePoint(s, key, value);
        }
    }

    private static void SetRunning(FireHydrantStatus status, string pumpId, Dictionary<string, double> byId, string mqttId)
    {
        if (!byId.TryGetValue(mqttId, out var v)) return;
        var pump = status.Pumps.FirstOrDefault(p => p.Id == pumpId);
        if (pump != null) pump.Running = v != 0;
    }

    private static void SetCount(FireHydrantStatus status, string pumpId, Dictionary<string, double> byId, string mqttId)
    {
        if (!byId.TryGetValue(mqttId, out var v)) return;
        var pump = status.Pumps.FirstOrDefault(p => p.Id == pumpId);
        if (pump != null) pump.Count = (int)Math.Round(v);
    }

    private static void SetPressurePoint(FireHydrantStatus status, string key, double value)
    {
        var point = status.PressurePoints.FirstOrDefault(p => p.Key == key);
        if (point != null) point.Value = Math.Round(value, 2);
    }

    private static FireHydrantStatus CreateDefault() => new()
    {
        Tanks =
        [
            new() { Id = "wt1", Label = "Water Tank 1", Capacity = 232, Unit = "m³", Level = 0 },
            new() { Id = "wt2", Label = "Water Tank 2", Capacity = 232, Unit = "m³", Level = 0 }
        ],
        Diesel = new() { Id = "diesel", Label = "Diesel Tank", Capacity = 283, Unit = "L", Level = 0 },
        Pumps =
        [
            new() { Id = "diesel", Label = "Diesel Pump", Kind = "main", Line = "hydrant", Running = false, Count = 0 },
            new() { Id = "hmain", Label = "Hydrant Main Pump", Kind = "main", Line = "hydrant", Running = false, Count = 0 },
            new() { Id = "hjockey", Label = "Hydrant Jockey Pump", Kind = "jockey", Line = "hydrant", Running = false, Count = 0 },
            new() { Id = "sjockey", Label = "Sprinkler Jockey Pump", Kind = "jockey", Line = "sprinkler", Running = false, Count = 0 },
            new() { Id = "smain", Label = "Sprinkler Main Pump", Kind = "main", Line = "sprinkler", Running = false, Count = 0 }
        ],
        Gauges =
        [
            new() { Id = "hydrant", Label = "Hydrant Pressure (bar)", Value = 0, Max = 10 },
            new() { Id = "sprinkler", Label = "Sprinkler Pressure (bar)", Value = 0, Max = 10 }
        ],
        // "ro" and "mrs" have no Kepware tag yet, so they stay null (shown as "--").
        PressurePoints =
        [
            new() { Key = "ev", Value = null },
            new() { Key = "g120", Value = null },
            new() { Key = "ro", Value = null },
            new() { Key = "fh", Value = null },
            new() { Key = "mrs", Value = null },
            new() { Key = "machine", Value = null },
            new() { Key = "canteen", Value = null },
            new() { Key = "engine", Value = null },
            new() { Key = "paint2", Value = null },
            new() { Key = "vehicle", Value = null },
            new() { Key = "paint1", Value = null },
            new() { Key = "warehouse", Value = null }
        ]
    };
}
