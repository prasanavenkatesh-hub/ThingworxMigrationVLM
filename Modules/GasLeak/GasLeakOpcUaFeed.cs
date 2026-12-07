using ControlTower.Models;

namespace ControlTower.Services;

// Feeds GasLeakStateStore from Kepware over the shared OPC UA connection with the tags in
// GasLeak:Tags (LPG Yard Lot 1/2 leak sensors, Paint Shop 2 gas detector healthy flags, sprinkler
// pressure) and runs the alert monitor after every batch - as the former "VallamGasLeakTopic"
// MQTT handler did. Also sends the Lot 1 / Lot 2 valve commands as OPC UA writes to the tags in
// GasLeak:ValveCommands (formerly MQTT publishes). Replaced GasLeakMqttBackgroundService on
// 2026-12-07 - store, bands and alert logic unchanged.
public class GasLeakOpcUaFeed : BackgroundService
{
    private readonly GasLeakStateStore _store;
    private readonly GasLeakAlertMonitor _alertMonitor;
    private readonly KepwareOpcUaConnection _connection;
    private readonly Dictionary<string, GasLeakValveCommandSettings> _valveCommands;
    private readonly ILogger<GasLeakOpcUaFeed> _logger;

    public GasLeakOpcUaFeed(GasLeakStateStore store, GasLeakAlertMonitor alertMonitor, KepwareOpcUaConnection connection, IConfiguration config, ILogger<GasLeakOpcUaFeed> logger)
    {
        _store = store;
        _alertMonitor = alertMonitor;
        _connection = connection;
        _valveCommands = config.GetSection("GasLeak:ValveCommands").Get<Dictionary<string, GasLeakValveCommandSettings>>()
            ?? new Dictionary<string, GasLeakValveCommandSettings>();
        _logger = logger;
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var tags = _store.Tags.All().Where(t => !string.IsNullOrWhiteSpace(t)).ToList();
        if (tags.Count == 0)
        {
            _logger.LogWarning("GasLeak:Tags is empty - Gas Leak dashboard gets no data");
            return Task.CompletedTask;
        }

        _connection.Register("LPG Gas Leak", tags, OnBatch, _store.SetConnected);
        return Task.CompletedTask;
    }

    private async Task OnBatch(IReadOnlyList<KepwareTagValue> batch)
    {
        try
        {
            _store.UpdateFromPayload(new KepwareGasLeakPayload
            {
                Timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                Values = batch.Select(v => new KepwareGasLeakValue
                {
                    Id = v.Id,
                    V = KepwareTagValueConverter.ToJson(v.Value),
                    Q = v.Good,
                    T = KepwareTagValueConverter.ToUnixMs(v.SourceTimeUtc)
                }).ToList()
            });
            await _alertMonitor.EvaluateAsync(_store.GetStatus());
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to process Gas Leak batch");
        }
    }

    // Writes a valve-open/close command for Lot 1 / Lot 2 (Paint Shop valves are read-only,
    // matching the source mashup) and flips the cached state so the UI responds immediately
    // instead of waiting for the tag to echo back. Returns null when sent, otherwise why not
    // (not connected, command tag not configured, Kepware refused the write).
    public async Task<string?> SendValveCommandAsync(string target)
    {
        if (!_valveCommands.TryGetValue(target, out var command) || string.IsNullOrWhiteSpace(command.Tag))
            return $"The valve command tag for '{target}' is not configured (GasLeak:ValveCommands:{target}:Tag); the command was not sent.";

        var status = _store.GetStatus();
        var zone = target == "lot1" ? status.Lot1 : status.Lot2;
        var open = !zone.ValveOpen;

        var error = await _connection.WriteAsync(command.Tag, open ? command.OpenValue : command.CloseValue);
        if (error != null) return error + "; the command was not sent.";

        zone.ValveOpen = open;
        return null;
    }
}
