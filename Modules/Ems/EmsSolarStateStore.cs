using ControlTower.Models;

namespace ControlTower.Services;

// Thread-safe holder for the latest live solar reading of the 2 feeder meters (tags in Ems:Tags).
// Keeps last-good raw values per tag rather than a computed snapshot, so a message missing one
// tag doesn't zero out the others (same pattern as FireHydrantStateStore).
public class EmsSolarStateStore
{
    private readonly object _lock = new();
    private double _activePower1, _activePower2, _realEnergy1, _realEnergy2;
    private bool _connected;
    private long _lastUpdated;
    // Server clock time (UTC) the last Kepware batch was processed - used by the header Kepware
    // indicator to judge whether data is actually flowing, independent of Kepware's clock.
    private DateTime? _lastReceivedUtc;
    private readonly EmsTagSettings _tags;

    public EmsSolarStateStore(IConfiguration config)
    {
        _tags = config.GetSection("Ems:Tags").Get<EmsTagSettings>() ?? new EmsTagSettings();
    }

    public EmsTagSettings Tags => _tags;

    public void SetConnected(bool connected) { lock (_lock) _connected = connected; }

    public void UpdateFromPayload(KepwareEmsPayload payload)
    {
        lock (_lock)
        {
            foreach (var v in payload.Values)
            {
                if (!v.Q || string.IsNullOrEmpty(v.Id)) continue;
                if (v.Id == _tags.Feeder1ActivePower) _activePower1 = v.V;
                else if (v.Id == _tags.Feeder2ActivePower) _activePower2 = v.V;
                else if (v.Id == _tags.Feeder1RealEnergy) _realEnergy1 = v.V;
                else if (v.Id == _tags.Feeder2RealEnergy) _realEnergy2 = v.V;
            }
            _connected = true;
            _lastUpdated = payload.Timestamp;
            _lastReceivedUtc = DateTime.UtcNow;
        }
    }

    public double LiveKw { get { lock (_lock) return Math.Round((_activePower1 + _activePower2) / 1000.0, 2); } }
    public double RealEnergySum { get { lock (_lock) return _realEnergy1 + _realEnergy2; } }
    public bool Connected { get { lock (_lock) return _connected; } }
    public long LastUpdated { get { lock (_lock) return _lastUpdated; } }
    public DateTime? LastReceivedUtc { get { lock (_lock) return _lastReceivedUtc; } }
}
