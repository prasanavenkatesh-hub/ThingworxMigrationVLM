using ControlTower.Models;

namespace ControlTower.Services;

// Thread-safe holder for the latest EB Real Time Monitoring snapshot, built from the Kepware tags
// in EbRtm:Tags by EbRtmOpcUaFeed and read by EbRtmController.
// Mirrors FireHydrantStateStore/GasLeakStateStore's shape/locking pattern.
public class EbRtmStateStore
{
    // Kepware tag ids for the single incomer meter this dashboard covers (EbRtm:Tags).
    private readonly EbRtmTagSettings _tags;

    private readonly object _lock = new();
    private readonly EbRtmStatus _status;

    // Server clock time (UTC) the last Kepware batch was processed - used by the header Kepware
    // indicator to judge whether data is actually flowing, independent of Kepware's clock.
    private DateTime? _lastReceivedUtc;

    public DateTime? LastReceivedUtc
    {
        get { lock (_lock) { return _lastReceivedUtc; } }
    }

    // Quality of the AvgVoltage tag in the latest payload that carried it (false = q:false or an
    // unparseable value such as "v":""); null until it has been received. EbRtmAlertMonitor
    // raises the "Kepware Tag Quality Lost / Retained" alerts from it (ThingWorx checkTagQuality).
    private bool? _avgVoltageQualityGood;

    public bool? AvgVoltageQualityGood
    {
        get { lock (_lock) { return _avgVoltageQualityGood; } }
    }

    public EbRtmTagSettings Tags => _tags;

    public EbRtmStateStore(IConfiguration config)
    {
        _tags = config.GetSection("EbRtm:Tags").Get<EbRtmTagSettings>() ?? new EbRtmTagSettings();
        _status = new EbRtmStatus
        {
            MaxDemandLimitKva = config.GetValue<double?>("EbRtm:MaxDemandLimitKva") ?? 9350
        };
    }

    public EbRtmStatus GetStatus()
    {
        lock (_lock)
        {
            // Shallow copy so PowerFailureCurrentDuration (which the monitor updates live, not
            // from a Kepware batch) can be layered on by the controller without a race on the
            // shared instance.
            return new EbRtmStatus
            {
                Connected = _status.Connected,
                LastUpdated = _status.LastUpdated,
                AvgVoltage = _status.AvgVoltage,
                AvgCurrent = _status.AvgCurrent,
                Frequency = _status.Frequency,
                ActivePower = _status.ActivePower,
                PowerFactorSigned = _status.PowerFactorSigned,
                MaxDemand = _status.MaxDemand,
                PresentDemand = _status.PresentDemand,
                RealEnergyIntoLoad = _status.RealEnergyIntoLoad,
                MaxDemandLimitKva = _status.MaxDemandLimitKva,
                PowerFailureActive = _status.PowerFailureActive,
                PowerFailureCurrentDurationSeconds = _status.PowerFailureCurrentDurationSeconds,
                PowerFailureCountToday = _status.PowerFailureCountToday
            };
        }
    }

    public void SetConnected(bool connected)
    {
        lock (_lock)
        {
            _status.Connected = connected;
        }
    }

    public void SetPowerFailureState(bool active, TimeSpan currentDuration, int countToday)
    {
        lock (_lock)
        {
            _status.PowerFailureActive = active;
            _status.PowerFailureCurrentDurationSeconds = currentDuration.TotalSeconds;
            _status.PowerFailureCountToday = countToday;
        }
    }

    public void UpdateFromPayload(KepwareEbRtmPayload payload)
    {
        lock (_lock)
        {
            var s = _status;

            foreach (var tag in payload.Values)
            {
                var parsed = KepwareValueParser.TryParseDouble(tag.V, out var value);
                if (string.IsNullOrEmpty(tag.Id)) continue;
                if (tag.Id == _tags.AvgVoltage) _avgVoltageQualityGood = tag.Q && parsed;
                if (!tag.Q || !parsed) continue;

                // Voltage/Active Power/Max Demand/Present Demand tags publish in base units
                // (V/W/VA) rather than the kV/kW/kVA the dashboard labels/gauges use - confirmed
                // against a live reading (e.g. 32148V observed for what should read ~32kV).
                // RealEnergyIntoLoad is deliberately left unscaled here - it's kept raw for all
                // calculations (logging, shift-delta math) and only divided by 1000 for display,
                // at the frontend.
                if (tag.Id == _tags.AvgVoltage) s.AvgVoltage = value / 1000.0;
                else if (tag.Id == _tags.AvgCurrent) s.AvgCurrent = value;
                else if (tag.Id == _tags.Frequency) s.Frequency = value;
                else if (tag.Id == _tags.ActivePower) s.ActivePower = value / 1000.0;
                else if (tag.Id == _tags.PowerFactor) s.PowerFactorSigned = value;
                else if (tag.Id == _tags.MaxDemand) s.MaxDemand = value / 1000.0;
                else if (tag.Id == _tags.PresentDemand) s.PresentDemand = value / 1000.0;
                else if (tag.Id == _tags.RealEnergy) s.RealEnergyIntoLoad = value;
            }

            s.Connected = true;
            s.LastUpdated = payload.Timestamp;
            _lastReceivedUtc = DateTime.UtcNow;
        }
    }

    // Snapshot used by loggers/monitors that need the raw shared instance's current numeric
    // values without the per-request copy GetStatus() makes (they only read, under the lock).
    public EbRtmReadingDto GetCurrentReading()
    {
        lock (_lock)
        {
            return new EbRtmReadingDto
            {
                Timestamp = DateTime.Now,
                AvgVoltage = _status.AvgVoltage,
                AvgCurrent = _status.AvgCurrent,
                Frequency = _status.Frequency,
                ActivePower = _status.ActivePower,
                PowerFactorSigned = _status.PowerFactorSigned,
                MaxDemand = _status.MaxDemand,
                PresentDemand = _status.PresentDemand,
                RealEnergyIntoLoad = _status.RealEnergyIntoLoad
            };
        }
    }
}
