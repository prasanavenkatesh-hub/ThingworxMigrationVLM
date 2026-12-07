using System.Buffers;
using System.Text;
using System.Text.Json;
using ControlTower.Models;
using MQTTnet;

namespace ControlTower.Services;

// Own MQTT connection for the Overall Safety dashboard: subscribes to OverallSafety:Mqtt:Topics
// (the Fire Hydrant and Gas Leak Kepware topics) and records every tag in OverallSafetyTagStore.
// Separate from the Fire Hydrant / Gas Leak connections so neither module is touched. Reconnect
// loop every 5 s, as the other MQTT services. Read-only: publishes nothing.
public class OverallSafetyMqttBackgroundService : BackgroundService
{
    private readonly OverallSafetyTagStore _store;
    private readonly OverallSafetySettings _settings;
    private readonly IConfiguration _config;
    private readonly ILogger<OverallSafetyMqttBackgroundService> _logger;
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public OverallSafetyMqttBackgroundService(OverallSafetyTagStore store, IConfiguration config, ILogger<OverallSafetyMqttBackgroundService> logger)
    {
        _store = store;
        _settings = config.GetSection("OverallSafety").Get<OverallSafetySettings>() ?? new OverallSafetySettings();
        _config = config;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var host = _settings.Mqtt.Host ?? _config["Mqtt:Host"] ?? "localhost";
        var port = _settings.Mqtt.Port ?? _config.GetValue<int?>("Mqtt:Port") ?? 1883;
        var topics = _settings.Mqtt.Topics.Where(t => !string.IsNullOrWhiteSpace(t)).Distinct().ToList();
        if (topics.Count == 0)
        {
            _logger.LogWarning("OverallSafety:Mqtt:Topics is empty - Overall Safety dashboard gets no data");
            return;
        }

        var client = new MqttClientFactory().CreateMqttClient();
        var options = new MqttClientOptionsBuilder()
            .WithTcpServer(host, port)
            .WithClientId($"ControlTower-OverallSafety-{Guid.NewGuid():N}")
            .WithCleanSession()
            .Build();

        client.ApplicationMessageReceivedAsync += e =>
        {
            try
            {
                var json = Encoding.UTF8.GetString(e.ApplicationMessage.Payload.ToArray());
                var payload = JsonSerializer.Deserialize<OverallSafetyMqttPayload>(json, JsonOptions);
                if (payload != null) _store.Update(e.ApplicationMessage.Topic, payload);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to process Overall Safety MQTT message on {Topic}", e.ApplicationMessage.Topic);
            }
            return Task.CompletedTask;
        };

        client.DisconnectedAsync += e =>
        {
            _logger.LogWarning("Overall Safety MQTT disconnected: {Reason}", e.Reason);
            return Task.CompletedTask;
        };

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (!client.IsConnected)
                {
                    await client.ConnectAsync(options, stoppingToken);
                    foreach (var topic in topics)
                        await client.SubscribeAsync(topic, cancellationToken: stoppingToken);
                    _logger.LogInformation("Overall Safety connected to MQTT {Host}:{Port}, topics {Topics}", host, port, string.Join(", ", topics));
                }
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                _logger.LogWarning(ex, "Overall Safety MQTT connection failed, retrying in 5s");
            }

            try { await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken); }
            catch (TaskCanceledException) { break; }
        }
    }
}
