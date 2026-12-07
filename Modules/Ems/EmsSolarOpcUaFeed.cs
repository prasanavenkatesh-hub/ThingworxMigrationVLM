using ControlTower.Models;

namespace ControlTower.Services;

// Feeds EmsSolarStateStore from Kepware over the shared OPC UA connection with the tags in
// Ems:Tags (2 solar feeder meters), and inserts the daily 00:15 baseline row into
// [ControlTowerVLM].[dbo].[SolarData] used for Today/Yesterday delta calculations plus the
// hourly HH:15 chart point - after every batch, as the former "vlmsolarlivetag" MQTT handler did.
// Replaced EmsSolarMqttBackgroundService on 2026-12-07 - store and logging unchanged.
public class EmsSolarOpcUaFeed : BackgroundService
{
    private readonly EmsSolarStateStore _store;
    private readonly EmsSolarDataRepository _repo;
    private readonly KepwareOpcUaConnection _connection;
    private readonly ILogger<EmsSolarOpcUaFeed> _logger;
    private DateTime? _lastDailyInsertDate;
    private DateTime? _lastHourlyInsert;

    public EmsSolarOpcUaFeed(EmsSolarStateStore store, EmsSolarDataRepository repo, KepwareOpcUaConnection connection, ILogger<EmsSolarOpcUaFeed> logger)
    {
        _store = store;
        _repo = repo;
        _connection = connection;
        _logger = logger;
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var tags = _store.Tags.All().Where(t => !string.IsNullOrWhiteSpace(t)).ToList();
        if (tags.Count == 0)
        {
            _logger.LogWarning("Ems:Tags is empty - EMS Renewable gets no live solar data");
            return Task.CompletedTask;
        }

        _connection.Register("EMS Renewable (Solar)", tags, OnBatch, _store.SetConnected);
        return Task.CompletedTask;
    }

    private async Task OnBatch(IReadOnlyList<KepwareTagValue> batch)
    {
        try
        {
            // Bad quality / non-numeric value -> q:false, which the store skips (as an MQTT q:false value).
            _store.UpdateFromPayload(new KepwareEmsPayload
            {
                Timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                Values = batch.Select(v =>
                {
                    var numeric = KepwareTagValueConverter.TryToDouble(v.Value, out var d);
                    return new KepwareEmsValue { Id = v.Id, V = numeric ? d : 0, Q = v.Good && numeric, T = KepwareTagValueConverter.ToUnixMs(v.SourceTimeUtc) };
                }).ToList()
            });
            await MaybeInsertDailyBaselineAsync();
            await MaybeInsertHourlyGraphPointAsync();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to process EMS Solar batch");
        }
    }

    // Fires once per day, the first message received during the 00:15 minute (acts on a
    // transition, not every tick - same convention as the FireHydrant loggers).
    private async Task MaybeInsertDailyBaselineAsync()
    {
        var now = DateTime.Now;
        if (now.Hour != 0 || now.Minute != 15) return;
        if (_lastDailyInsertDate == now.Date) return;
        _lastDailyInsertDate = now.Date;
        try
        {
            await _repo.InsertAsync(now, _store.LiveKw, _store.RealEnergySum);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to insert daily EMS Solar baseline row");
        }
    }

    // One point per hour at HH:15 (00:15 to next day's 00:15), for the hourly Live(kW) chart.
    private async Task MaybeInsertHourlyGraphPointAsync()
    {
        var now = DateTime.Now;
        if (now.Minute != 15) return;
        if (_lastHourlyInsert.HasValue && _lastHourlyInsert.Value.Date == now.Date && _lastHourlyInsert.Value.Hour == now.Hour) return;
        _lastHourlyInsert = now;
        try
        {
            await _repo.InsertLiveGraphPointAsync(now, (long)Math.Round(_store.LiveKw));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to insert EMS Solar hourly graph point");
        }
    }
}
