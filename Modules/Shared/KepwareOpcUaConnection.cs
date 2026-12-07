using System.Net;
using System.Text;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Opc.Ua;
using Opc.Ua.Client;
using Opc.Ua.Configuration;

namespace ControlTower.Services;

// ---------------------------------------------------------------------------------------------
// Shared OPC UA client connection to the Kepware server (settings: "KepwareOpcUa" section) - the
// only way the app talks to Kepware (it replaced the Kepware MQTT feeds on 2026-12-07). A module
// registers the Kepware tag ids it needs (from its own appsettings section) and receives, every
// BatchIntervalSeconds, the latest value + quality of each of those tags - the same content as the
// former Kepware MQTT batch message (id / v / q / t), so the module's state store, rules and
// loggers did not change. A tag only appears in a batch after Kepware has reported it at least
// once. Batches stop while the session is down, so a module's "nothing received for N seconds =
// no data" rule still applies; modules are also told when the session goes up / down.
//
// One session for all modules, one monitored item per tag (node id "ns=<NamespaceIndex>;s=<tag
// id>" - the same tag id string the MQTT agent used). Each module's batch handler runs on its own
// task, so a slow database write in one module never delays another module's data (a batch is
// skipped for a module whose previous batch is still being processed). The only write is
// WriteAsync, used by the Gas Leak valve command.
// ---------------------------------------------------------------------------------------------

public class KepwareOpcUaSettings
{
    public string EndpointUrl { get; set; } = "";
    // false = the server's "None" endpoint (no signing / encryption); true = the most secure
    // endpoint the server offers (Kepware must then trust this app's certificate).
    public bool UseSecurity { get; set; }
    // Empty = anonymous login.
    public string UserName { get; set; } = "";
    public string Password { get; set; } = "";
    public int NamespaceIndex { get; set; } = 2;
    public int SamplingIntervalMs { get; set; } = 1000;
    public int PublishingIntervalMs { get; set; } = 1000;
    public int BatchIntervalSeconds { get; set; } = 5;
    // Header "Kepware" pill: a feed counts as receiving if a batch arrived within this many seconds
    // (read by KepwareStatusController).
    public int StaleAfterSeconds { get; set; } = 60;
    public int ReconnectSeconds { get; set; } = 5;
    public int OperationTimeoutSeconds { get; set; } = 15;
    public int SessionTimeoutSeconds { get; set; } = 60;
    public string ApplicationName { get; set; } = "ControlTower";
    // Folder (relative to the content root) for this app's own certificate and trusted /
    // rejected server certificates. Created on first start; not part of git.
    public string CertificateStorePath { get; set; } = "pki";
    // Accept the Kepware server certificate without it being in the trusted folder.
    public bool AutoAcceptServerCertificate { get; set; } = true;
}

// One tag in a batch. Value is null when Kepware reports Bad quality.
public record KepwareTagValue(string Id, object? Value, bool Good, DateTime? SourceTimeUtc);

public static class KepwareOpcUaModule
{
    // Called by every module that can read from OPC UA; registers the shared connection once.
    public static IServiceCollection AddKepwareOpcUa(this IServiceCollection services)
    {
        if (services.Any(d => d.ServiceType == typeof(KepwareOpcUaConnection))) return services;
        services.TryAddSingleton<KepwareOpcUaConnection>();
        services.AddHostedService(sp => sp.GetRequiredService<KepwareOpcUaConnection>());
        return services;
    }
}

public sealed class KepwareOpcUaConnection : BackgroundService
{
    private sealed class Registration(string name, string[] tagIds, Func<IReadOnlyList<KepwareTagValue>, Task> onBatch, Action<bool>? onConnectionChanged)
    {
        public string Name { get; } = name;
        public string[] TagIds { get; } = tagIds;
        public Func<IReadOnlyList<KepwareTagValue>, Task> OnBatch { get; } = onBatch;
        public Action<bool>? OnConnectionChanged { get; } = onConnectionChanged;
        public int Busy;   // 1 while a batch is being processed
    }

    private readonly IConfiguration _config;
    private readonly IHostEnvironment _env;
    private readonly ILogger<KepwareOpcUaConnection> _logger;

    private readonly object _lock = new();
    private readonly List<Registration> _registrations = new();
    private readonly Dictionary<string, KepwareTagValue> _latest = new(StringComparer.Ordinal);
    private bool _itemsDirty;

    private Opc.Ua.Client.ISession? _session;
    private Subscription? _subscription;
    private volatile bool _healthy;
    private bool _reportedConnected;
    private readonly KepwareOpcUaSettings _settings;

    public KepwareOpcUaConnection(IConfiguration config, IHostEnvironment env, ILogger<KepwareOpcUaConnection> logger)
    {
        _config = config;
        _env = env;
        _logger = logger;
        _settings = config.GetSection("KepwareOpcUa").Get<KepwareOpcUaSettings>() ?? new KepwareOpcUaSettings();
    }

    public bool Connected => _healthy;

    // A module asks for its tags; batches go to onBatch, session up / down to onConnectionChanged
    // (both called on a background thread).
    public void Register(string name, IEnumerable<string> tagIds, Func<IReadOnlyList<KepwareTagValue>, Task> onBatch, Action<bool>? onConnectionChanged = null)
    {
        var ids = tagIds.Where(t => !string.IsNullOrWhiteSpace(t)).Distinct(StringComparer.Ordinal).ToArray();
        lock (_lock)
        {
            _registrations.Add(new Registration(name, ids, onBatch, onConnectionChanged));
            _itemsDirty = true;
        }
        _logger.LogInformation("Kepware OPC UA: {Name} registered {Count} tags", name, ids.Length);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var s = _settings;
        await Task.Yield();

        ApplicationConfiguration? appConfig = null;
        var nextBatch = DateTime.UtcNow;
        var nextConnect = DateTime.UtcNow;

        while (!stoppingToken.IsCancellationRequested)
        {
            bool anyRegistration;
            lock (_lock) anyRegistration = _registrations.Count > 0;

            if (anyRegistration)
            {
                if (string.IsNullOrWhiteSpace(s.EndpointUrl))
                {
                    _logger.LogWarning("KepwareOpcUa:EndpointUrl is empty - OPC UA feeds get no data");
                    return;
                }

                try
                {
                    if ((_session is null || !_healthy || !_session.Connected) && DateTime.UtcNow >= nextConnect)
                    {
                        nextConnect = DateTime.UtcNow.AddSeconds(s.ReconnectSeconds);
                        appConfig ??= await CreateApplicationConfigAsync(s, stoppingToken);
                        await ConnectAsync(appConfig, s, stoppingToken);
                    }

                    bool dirty;
                    lock (_lock) dirty = _itemsDirty;
                    if (_healthy && dirty) await SyncMonitoredItemsAsync(s, stoppingToken);

                    if (_healthy && DateTime.UtcNow >= nextBatch)
                    {
                        nextBatch = DateTime.UtcNow.AddSeconds(Math.Max(1, s.BatchIntervalSeconds));
                        DeliverBatches();
                    }
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    _logger.LogWarning(ex, "Kepware OPC UA connection to {Url} failed, retrying in {Seconds}s", s.EndpointUrl, s.ReconnectSeconds);
                    await CloseSessionAsync();
                }

                ReportConnectionState();
            }

            try { await Task.Delay(500, stoppingToken); }
            catch (TaskCanceledException) { break; }
        }

        await CloseSessionAsync();
    }

    private async Task<ApplicationConfiguration> CreateApplicationConfigAsync(KepwareOpcUaSettings s, CancellationToken ct)
    {
        var pki = Path.Combine(_env.ContentRootPath, s.CertificateStorePath);
        var host = Dns.GetHostName();

        var config = new ApplicationConfiguration
        {
            ApplicationName = s.ApplicationName,
            ApplicationUri = $"urn:{host}:{s.ApplicationName}",
            ProductUri = $"urn:{s.ApplicationName}",
            ApplicationType = ApplicationType.Client,
            SecurityConfiguration = new SecurityConfiguration
            {
                ApplicationCertificate = new CertificateIdentifier
                {
                    StoreType = CertificateStoreType.Directory,
                    StorePath = Path.Combine(pki, "own"),
                    SubjectName = $"CN={s.ApplicationName}, DC={host}"
                },
                TrustedIssuerCertificates = new CertificateTrustList { StoreType = CertificateStoreType.Directory, StorePath = Path.Combine(pki, "issuer") },
                TrustedPeerCertificates = new CertificateTrustList { StoreType = CertificateStoreType.Directory, StorePath = Path.Combine(pki, "trusted") },
                RejectedCertificateStore = new CertificateTrustList { StoreType = CertificateStoreType.Directory, StorePath = Path.Combine(pki, "rejected") },
                AutoAcceptUntrustedCertificates = s.AutoAcceptServerCertificate,
                AddAppCertToTrustedStore = false
            },
            TransportConfigurations = new TransportConfigurationCollection(),
            TransportQuotas = new TransportQuotas { OperationTimeout = s.OperationTimeoutSeconds * 1000 },
            ClientConfiguration = new ClientConfiguration { DefaultSessionTimeout = s.SessionTimeoutSeconds * 1000 }
        };

        await config.ValidateAsync(ApplicationType.Client, ct);
        config.CertificateValidator.CertificateValidation += (_, e) =>
        {
            if (s.AutoAcceptServerCertificate && e.Error.StatusCode == Opc.Ua.StatusCodes.BadCertificateUntrusted) e.Accept = true;
        };

        // Creates this app's self-signed certificate in <pki>/own on first start.
        var app = new ApplicationInstance { ApplicationName = s.ApplicationName, ApplicationType = ApplicationType.Client, ApplicationConfiguration = config };
        await app.CheckApplicationInstanceCertificatesAsync(true, null, ct);
        return config;
    }

    private async Task ConnectAsync(ApplicationConfiguration appConfig, KepwareOpcUaSettings s, CancellationToken ct)
    {
        await CloseSessionAsync();

        var description = await CoreClientUtils.SelectEndpointAsync(appConfig, s.EndpointUrl, s.UseSecurity, s.OperationTimeoutSeconds * 1000, ct);
        var endpoint = new ConfiguredEndpoint(null, description, EndpointConfiguration.Create(appConfig));
        IUserIdentity identity = string.IsNullOrEmpty(s.UserName)
            ? new UserIdentity(new AnonymousIdentityToken())
            : new UserIdentity(s.UserName, Encoding.UTF8.GetBytes(s.Password ?? ""));

        var session = await DefaultSessionFactory.Instance.CreateAsync(
            appConfig, endpoint, false, false, $"{s.ApplicationName}-{Environment.MachineName}",
            (uint)(s.SessionTimeoutSeconds * 1000), identity, null, ct);

        session.KeepAlive += (_, e) =>
        {
            if (ServiceResult.IsBad(e.Status) && _healthy)
            {
                _healthy = false;
                _logger.LogWarning("Kepware OPC UA keep-alive failed: {Status}", e.Status);
            }
        };

        lock (_lock)
        {
            _latest.Clear();      // the new subscription sends every tag's current value again
            _itemsDirty = true;
        }
        _session = session;
        _subscription = null;
        _healthy = true;
        _logger.LogInformation("Kepware OPC UA connected to {Url} ({Security}, {Login})",
            s.EndpointUrl, description.SecurityPolicyUri?.Split('#').LastOrDefault(), string.IsNullOrEmpty(s.UserName) ? "anonymous" : "user " + s.UserName);
    }

    private async Task SyncMonitoredItemsAsync(KepwareOpcUaSettings s, CancellationToken ct)
    {
        if (_session is null) return;

        string[] tags;
        lock (_lock)
        {
            tags = _registrations.SelectMany(r => r.TagIds).Distinct(StringComparer.Ordinal).ToArray();
            _itemsDirty = false;
        }

        if (_subscription is null)
        {
            _subscription = new Subscription(_session.DefaultSubscription)
            {
                DisplayName = s.ApplicationName,
                PublishingInterval = s.PublishingIntervalMs,
                PublishingEnabled = true
            };
            _session.AddSubscription(_subscription);
            await _subscription.CreateAsync(ct);
        }

        var existing = _subscription.MonitoredItems.Select(m => m.DisplayName).ToHashSet(StringComparer.Ordinal);
        var added = new List<MonitoredItem>();
        foreach (var tag in tags.Where(t => !existing.Contains(t)))
        {
            var item = new MonitoredItem(_subscription.DefaultItem)
            {
                DisplayName = tag,
                StartNodeId = new NodeId(tag, (ushort)s.NamespaceIndex),
                AttributeId = Attributes.Value,
                SamplingInterval = s.SamplingIntervalMs,
                QueueSize = 1,
                DiscardOldest = true
            };
            item.Notification += OnNotification;
            _subscription.AddItem(item);
            added.Add(item);
        }
        if (added.Count == 0) return;

        await _subscription.ApplyChangesAsync(ct);
        foreach (var item in added.Where(i => ServiceResult.IsBad(i.Status.Error)))
            _logger.LogWarning("Kepware OPC UA: tag {Tag} could not be monitored: {Error}", item.DisplayName, item.Status.Error);
    }

    private void OnNotification(MonitoredItem item, MonitoredItemNotificationEventArgs e)
    {
        if (e.NotificationValue is not MonitoredItemNotification n || n.Value is null) return;
        var dv = n.Value;
        var bad = StatusCode.IsBad(dv.StatusCode);
        // Good -> q:true; Uncertain / Bad -> q:false, as the Kepware MQTT agent reports them.
        var value = new KepwareTagValue(
            item.DisplayName,
            bad ? null : dv.Value,
            StatusCode.IsGood(dv.StatusCode),
            dv.SourceTimestamp == DateTime.MinValue ? null : dv.SourceTimestamp);
        lock (_lock) _latest[item.DisplayName] = value;
    }

    private void DeliverBatches()
    {
        List<(Registration Reg, List<KepwareTagValue> Values)> batches;
        lock (_lock)
        {
            batches = _registrations
                .Select(r => (r, r.TagIds.Where(_latest.ContainsKey).Select(t => _latest[t]).ToList()))
                .ToList();
        }

        foreach (var (reg, values) in batches)
        {
            if (values.Count == 0) continue;
            // Previous batch still running (e.g. a slow database insert): skip this one for that module.
            if (Interlocked.CompareExchange(ref reg.Busy, 1, 0) != 0) continue;
            _ = Task.Run(async () =>
            {
                try { await reg.OnBatch(values); }
                catch (Exception ex) { _logger.LogWarning(ex, "Kepware OPC UA: {Name} failed to process a batch", reg.Name); }
                finally { Volatile.Write(ref reg.Busy, 0); }
            });
        }
    }

    // Tells every module when the session goes up / down (as the MQTT connect / disconnect events did).
    private void ReportConnectionState()
    {
        var connected = _healthy;
        if (connected == _reportedConnected) return;
        _reportedConnected = connected;

        List<Registration> regs;
        lock (_lock) regs = _registrations.ToList();
        foreach (var reg in regs)
        {
            try { reg.OnConnectionChanged?.Invoke(connected); }
            catch (Exception ex) { _logger.LogWarning(ex, "Kepware OPC UA: {Name} failed to handle a connection change", reg.Name); }
        }
    }

    // Writes one value to a Kepware tag (Gas Leak valve command). The text value is converted to
    // the tag's own data type (e.g. "OPEN" for a String tag, "1" / "true" for a Boolean tag).
    // Returns null on success, otherwise the reason it was not written.
    public async Task<string?> WriteAsync(string tagId, string value, CancellationToken ct = default)
    {
        var session = _session;
        if (session is null || !_healthy || !session.Connected) return "Kepware OPC UA is not connected";

        var nodeId = new NodeId(tagId, (ushort)_settings.NamespaceIndex);
        try
        {
            var typeRead = await session.ReadAsync(null, 0, TimestampsToReturn.Neither,
                new ReadValueIdCollection { new ReadValueId { NodeId = nodeId, AttributeId = Attributes.DataType } }, ct);
            var typeResult = typeRead.Results[0];
            if (StatusCode.IsBad(typeResult.StatusCode) || typeResult.Value is not NodeId dataType)
                return $"Kepware tag '{tagId}' not found ({typeResult.StatusCode})";

            var builtIn = TypeInfo.GetBuiltInType(dataType);
            object converted;
            try { converted = TypeInfo.Cast(value, builtIn); }
            catch (Exception) { return $"'{value}' is not a valid {builtIn} value for Kepware tag '{tagId}'"; }

            var write = await session.WriteAsync(null,
                new WriteValueCollection { new WriteValue { NodeId = nodeId, AttributeId = Attributes.Value, Value = new DataValue(new Variant(converted)) } }, ct);
            var status = write.Results[0];
            if (StatusCode.IsBad(status))
                return $"Kepware refused the write to '{tagId}': {status}";

            _logger.LogInformation("Kepware OPC UA: wrote {Value} to {Tag}", value, tagId);
            return null;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Kepware OPC UA: write to {Tag} failed", tagId);
            return $"Write to Kepware tag '{tagId}' failed: {ex.Message}";
        }
    }

    private async Task CloseSessionAsync()
    {
        _healthy = false;
        var session = _session;
        _session = null;
        _subscription = null;
        if (session is null) return;
        try { await session.CloseAsync(); } catch { /* already gone */ }
        try { session.Dispose(); } catch { /* ignore */ }
    }
}

// Converts an OPC UA tag value into the value kinds the Kepware MQTT agent used to send, so each
// module can fill its existing payload classes (id / v / q / t) without changing its store.
public static class KepwareTagValueConverter
{
    // JSON value as the MQTT agent sent it: number, boolean or string; "" for a Bad-quality tag.
    public static System.Text.Json.JsonElement ToJson(object? value) => value switch
    {
        null => System.Text.Json.JsonSerializer.SerializeToElement(""),
        bool b => System.Text.Json.JsonSerializer.SerializeToElement(b),
        string s => System.Text.Json.JsonSerializer.SerializeToElement(s),
        float f => System.Text.Json.JsonSerializer.SerializeToElement(FloatToDouble(f)),
        sbyte or byte or short or ushort or int or uint or long or ulong or double or decimal
            => System.Text.Json.JsonSerializer.SerializeToElement(Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture)),
        _ => System.Text.Json.JsonSerializer.SerializeToElement(value.ToString() ?? "")
    };

    // Numeric value for the modules whose payload value is a plain double (Fire Hydrant, EMS).
    // false when the value is missing (Bad quality) or not a number.
    public static bool TryToDouble(object? value, out double result)
    {
        switch (value)
        {
            case bool b: result = b ? 1 : 0; return true;
            case float f: result = FloatToDouble(f); return true;
            case sbyte or byte or short or ushort or int or uint or long or ulong or double or decimal:
                result = Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture); return true;
            case string s:
                return double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out result);
            default: result = 0; return false;
        }
    }

    // Kepware source time as Unix milliseconds (the MQTT "t"); 0 when unknown.
    public static long ToUnixMs(DateTime? sourceTimeUtc) =>
        sourceTimeUtc.HasValue ? new DateTimeOffset(DateTime.SpecifyKind(sourceTimeUtc.Value, DateTimeKind.Utc)).ToUnixTimeMilliseconds() : 0;

    // A float via its shortest text form, so 7.61f stays 7.61 (not 7.610000133514404).
    private static double FloatToDouble(float f) =>
        double.Parse(f.ToString(System.Globalization.CultureInfo.InvariantCulture), System.Globalization.CultureInfo.InvariantCulture);
}
