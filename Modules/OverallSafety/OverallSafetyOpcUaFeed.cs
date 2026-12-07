using ControlTower.Models;

namespace ControlTower.Services;

// Kepware feed for the Overall Safety dashboard: registers the OverallSafety:Tags with the shared
// KepwareOpcUaConnection and passes every batch to OverallSafetyTagStore in the same shape as the
// former Kepware MQTT message, so the store, the rules in OverallSafetyService, the API and the
// screen are unchanged (OverallSafetyMqttBackgroundService was removed on 2026-12-07).
public class OverallSafetyOpcUaFeed : BackgroundService
{
    // Plays the role of the MQTT topic in OverallSafetyTagStore (its staleness is kept per topic).
    public const string SourceName = "opcua";

    private readonly OverallSafetyTagStore _store;
    private readonly KepwareOpcUaConnection _connection;
    private readonly OverallSafetySettings _settings;
    private readonly ILogger<OverallSafetyOpcUaFeed> _logger;

    public OverallSafetyOpcUaFeed(OverallSafetyTagStore store, KepwareOpcUaConnection connection, IConfiguration config, ILogger<OverallSafetyOpcUaFeed> logger)
    {
        _store = store;
        _connection = connection;
        _settings = config.GetSection("OverallSafety").Get<OverallSafetySettings>() ?? new OverallSafetySettings();
        _logger = logger;
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var tagIds = _settings.Tags.Values.Select(t => t.Id).ToList();
        if (tagIds.Count == 0)
        {
            _logger.LogWarning("OverallSafety:Tags is empty - Overall Safety dashboard gets no data");
            return Task.CompletedTask;
        }

        _connection.Register("Overall Safety", tagIds, batch =>
        {
            _store.Update(SourceName, ToPayload(batch));
            return Task.CompletedTask;
        });
        return Task.CompletedTask;
    }

    private static OverallSafetyKepwarePayload ToPayload(IReadOnlyList<KepwareTagValue> batch) => new()
    {
        Timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
        Values = batch.Select(v => new OverallSafetyKepwareValue
        {
            Id = v.Id,
            V = KepwareTagValueConverter.ToJson(v.Value),
            Q = v.Good,
            T = KepwareTagValueConverter.ToUnixMs(v.SourceTimeUtc)
        }).ToList()
    };
}
