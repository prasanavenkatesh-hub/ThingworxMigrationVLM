using ControlTower.Models;

namespace ControlTower.Services;

// Feeds FireHydrantStateStore from Kepware over the shared OPC UA connection (KepwareOpcUaConnection)
// with the tags in FireHydrant:Tags - two groups, handled exactly as the former two MQTT topics:
// PumpRoom (tanks / gauges / pumps, also drives the pump count and duration loggers) and
// OtherLocations (shopfloor pressure grid); the alert monitor runs after either. Replaced
// FireHydrantMqttBackgroundService on 2026-12-07 - store, rules and loggers unchanged.
public class FireHydrantOpcUaFeed : BackgroundService
{
    private readonly FireHydrantStateStore _store;
    private readonly FireHydrantAlertMonitor _alertMonitor;
    private readonly FireHydrantPumpCountLogger _pumpCountLogger;
    private readonly FireHydrantPumpDurationLogger _pumpDurationLogger;
    private readonly KepwareOpcUaConnection _connection;
    private readonly ILogger<FireHydrantOpcUaFeed> _logger;

    public FireHydrantOpcUaFeed(FireHydrantStateStore store, FireHydrantAlertMonitor alertMonitor, FireHydrantPumpCountLogger pumpCountLogger, FireHydrantPumpDurationLogger pumpDurationLogger, KepwareOpcUaConnection connection, ILogger<FireHydrantOpcUaFeed> logger)
    {
        _store = store;
        _alertMonitor = alertMonitor;
        _pumpCountLogger = pumpCountLogger;
        _pumpDurationLogger = pumpDurationLogger;
        _connection = connection;
        _logger = logger;
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var tags = _store.Tags;
        if (!tags.PumpRoom.All().Any(t => !string.IsNullOrWhiteSpace(t)) && tags.OtherLocations.Count == 0)
        {
            _logger.LogWarning("FireHydrant:Tags is empty - Fire Hydrant dashboard gets no data");
            return Task.CompletedTask;
        }

        _connection.Register("Fire Hydrant (pump room)", tags.PumpRoom.All(), OnPumpRoomBatch, _store.SetConnected);
        _connection.Register("Fire Hydrant (other locations)", tags.OtherLocations.Values, OnOtherLocationsBatch);
        return Task.CompletedTask;
    }

    private async Task OnPumpRoomBatch(IReadOnlyList<KepwareTagValue> batch)
    {
        try
        {
            _store.UpdateFromPayload(ToPayload(batch));
            // Pump counts/on-off state only come from the pump-room tags.
            await _pumpCountLogger.EvaluateAsync(_store.GetStatus());
            await _pumpDurationLogger.EvaluateAsync(_store.GetStatus());
            await _alertMonitor.EvaluateAsync(_store.GetStatus());
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to process Fire Hydrant pump room batch");
        }
    }

    private async Task OnOtherLocationsBatch(IReadOnlyList<KepwareTagValue> batch)
    {
        try
        {
            _store.UpdateFromOtherLocationsPayload(ToPayload(batch));
            await _alertMonitor.EvaluateAsync(_store.GetStatus());
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to process Fire Hydrant other locations batch");
        }
    }

    // Bad quality / non-numeric value -> q:false, which the store skips (as an MQTT q:false value).
    private static KepwareHydrantPayload ToPayload(IReadOnlyList<KepwareTagValue> batch) => new()
    {
        Timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
        Values = batch.Select(v =>
        {
            var numeric = KepwareTagValueConverter.TryToDouble(v.Value, out var d);
            return new KepwareHydrantValue { Id = v.Id, V = numeric ? d : 0, Q = v.Good && numeric, T = KepwareTagValueConverter.ToUnixMs(v.SourceTimeUtc) };
        }).ToList()
    };
}
