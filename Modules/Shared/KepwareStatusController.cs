using ControlTower.Services;
using Microsoft.AspNetCore.Mvc;

namespace ControlTower.Controllers;

// Aggregated health of every dashboard's Kepware feed, for the header's "Kepware" indicator. A
// feed counts as good only if data is actually arriving - i.e. a batch was processed within the
// last KepwareOpcUa:StaleAfterSeconds (default 60) - not merely if the OPC UA session is open.
// Ages are measured on the server's own clock (when each batch was received), so a skewed
// Kepware clock can't make a live feed look stale or vice versa. Read-only and in-memory.
// (Was MqttStatusController / GET /api/mqtt/status until the move from MQTT to OPC UA, 2026-12-07.)
[ApiController]
[Route("api/kepware")]
public class KepwareStatusController : ControllerBase
{
    private readonly FireHydrantStateStore _fireHydrant;
    private readonly GasLeakStateStore _gasLeak;
    private readonly EbRtmStateStore _ebRtm;
    private readonly EmsSolarStateStore _emsSolar;
    private readonly OverallSafetyTagStore _overallSafety;
    private readonly double _staleAfterSeconds;

    public KepwareStatusController(FireHydrantStateStore fireHydrant, GasLeakStateStore gasLeak, EbRtmStateStore ebRtm, EmsSolarStateStore emsSolar, OverallSafetyTagStore overallSafety, IConfiguration config)
    {
        _fireHydrant = fireHydrant;
        _gasLeak = gasLeak;
        _ebRtm = ebRtm;
        _emsSolar = emsSolar;
        _overallSafety = overallSafety;
        _staleAfterSeconds = config.GetValue<double?>("KepwareOpcUa:StaleAfterSeconds") ?? 60;
    }

    [HttpGet("status")]
    public ActionResult<List<KepwareFeedStatusDto>> GetStatus()
    {
        return Ok(new List<KepwareFeedStatusDto>
        {
            Build("Fire Hydrant", _fireHydrant.LastReceivedUtc),
            Build("LPG Gas Leak", _gasLeak.LastReceivedUtc),
            Build("EMS Renewable (Solar)", _emsSolar.LastReceivedUtc),
            Build("EB-Real Time Monitoring", _ebRtm.LastReceivedUtc),
            Build("Overall Safety", _overallSafety.LastReceivedUtc)
        });
    }

    private KepwareFeedStatusDto Build(string name, DateTime? lastReceivedUtc)
    {
        double? age = lastReceivedUtc.HasValue ? Math.Max(0, (DateTime.UtcNow - lastReceivedUtc.Value).TotalSeconds) : null;
        return new KepwareFeedStatusDto
        {
            Name = name,
            Receiving = age.HasValue && age.Value <= _staleAfterSeconds,
            SecondsSinceLastData = age.HasValue ? Math.Round(age.Value) : null
        };
    }
}

public class KepwareFeedStatusDto
{
    public string Name { get; set; } = "";
    public bool Receiving { get; set; }                 // data arrived within the stale window
    public double? SecondsSinceLastData { get; set; }   // null if nothing received since app start
}
