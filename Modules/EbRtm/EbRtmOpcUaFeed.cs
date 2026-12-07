using ControlTower.Models;

namespace ControlTower.Services;

// Feeds EbRtmStateStore from Kepware over the shared OPC UA connection with the tags in
// EbRtm:Tags (single 33KV incomer meter VLM_EMS.Meter4_SID7). After every batch it runs the
// reading logger, the power failure monitor and the alert monitor, in that order - exactly as the
// former "vlmEnergyMonitoring" MQTT handler did. Replaced EbRtmMqttBackgroundService on
// 2026-12-07 - store, loggers and alert rules unchanged.
public class EbRtmOpcUaFeed : BackgroundService
{
    private readonly EbRtmStateStore _store;
    private readonly EbRtmReadingLogger _readingLogger;
    private readonly EbRtmPowerFailureMonitor _powerFailureMonitor;
    private readonly EbRtmAlertMonitor _alertMonitor;
    private readonly KepwareOpcUaConnection _connection;
    private readonly ILogger<EbRtmOpcUaFeed> _logger;

    public EbRtmOpcUaFeed(EbRtmStateStore store, EbRtmReadingLogger readingLogger, EbRtmPowerFailureMonitor powerFailureMonitor, EbRtmAlertMonitor alertMonitor, KepwareOpcUaConnection connection, ILogger<EbRtmOpcUaFeed> logger)
    {
        _store = store;
        _readingLogger = readingLogger;
        _powerFailureMonitor = powerFailureMonitor;
        _alertMonitor = alertMonitor;
        _connection = connection;
        _logger = logger;
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var tags = _store.Tags.All().Where(t => !string.IsNullOrWhiteSpace(t)).ToList();
        if (tags.Count == 0)
        {
            _logger.LogWarning("EbRtm:Tags is empty - EB Real Time Monitoring gets no data");
            return Task.CompletedTask;
        }

        _connection.Register("EB-Real Time Monitoring", tags, OnBatch, _store.SetConnected);
        return Task.CompletedTask;
    }

    private async Task OnBatch(IReadOnlyList<KepwareTagValue> batch)
    {
        try
        {
            _store.UpdateFromPayload(new KepwareEbRtmPayload
            {
                Timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                Values = batch.Select(v => new KepwareEbRtmValue
                {
                    Id = v.Id,
                    V = KepwareTagValueConverter.ToJson(v.Value),
                    Q = v.Good,
                    T = KepwareTagValueConverter.ToUnixMs(v.SourceTimeUtc)
                }).ToList()
            });

            var reading = _store.GetCurrentReading();
            await _readingLogger.EvaluateAsync(reading);
            if (reading.AvgVoltage.HasValue) await _powerFailureMonitor.EvaluateAsync(reading.AvgVoltage.Value);
            await _alertMonitor.EvaluateAsync(reading, _store.AvgVoltageQualityGood);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to process EB Real Time Monitoring batch");
        }
    }
}
