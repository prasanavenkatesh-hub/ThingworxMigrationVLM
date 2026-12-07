using System.Globalization;
using ControlTower.Models;

namespace ControlTower.Services;

// Port of the ThingWorx Thing RE_SafetyHelper_TH (project Safety) for Dashboards > Overall Safety
// Monitoring. Reads the latest tags from OverallSafetyTagStore; which tiles each area has and which
// tags they check come from OverallSafety:Areas / :Systems in appsettings.json (read on every call,
// so edits apply without a restart). Read-only, nothing is written anywhere.
//
//  GetPannelInfo      -> tiles per area (GetStatus().Areas)
//  GetOverAll         -> SYSTEM rows (GetStatus().Systems); LIVE = getFH/LPGDataforOverallLayout_LiveStatus,
//                        HEALTH = getFH/LPGDataforOverallLayout_Health (tag quality)
//  GetPannelTAGInfo   -> GetAreaTags()
//  GetSelectedOverAllRow / GetAreaInfo / DEV -> frontend only (row click opens our own tab; labels)
//
// Deliberate differences from ThingWorx (agreed with the user 2026-12-04):
//  - Tile colour: grey = no data, green = good, red = bad. ThingWorx showed FH Room / LPG red when
//    there was no data and left every area hydrant tile grey "0.0 bar"; here the area hydrant tiles
//    show the live pressures of the vlmfirehydrantotherlocation tags.
//  - FH Room message showed the sprinkler pressure twice; here sprinkler & hydrant.
//  - LPG Yard (and the LPG LIVE row) counted a gas level > 0 as good; here bad = above
//    Gas:BadAbove (40, the Gas Leak dashboard's red band).
//  - Fire Hydrant HEALTH checked the diesel tank level + sprinkler pressure; here the two pressures.
//  - HEALTH had no result for quality mixes outside its three branches; here: any UNKNOWN -> ?,
//    all GOOD -> tick, otherwise cross.
//  - The tag pop-up listed only BAD tags (and named the LPG Yard lots "LPG HWG 3/4"); here every
//    tag of the area with its value and quality.
public class OverallSafetyService
{
    private readonly OverallSafetyTagStore _store;
    private readonly IConfiguration _config;

    public OverallSafetyService(OverallSafetyTagStore store, IConfiguration config)
    {
        _store = store;
        _config = config;
    }

    private OverallSafetySettings Settings() =>
        _config.GetSection("OverallSafety").Get<OverallSafetySettings>() ?? new OverallSafetySettings();

    public OverallSafetyStatusDto GetStatus()
    {
        var s = Settings();
        var dto = new OverallSafetyStatusDto
        {
            RefreshSeconds = Math.Max(1, s.RefreshSeconds),
            LastReceived = _store.LastReceivedUtc?.ToLocalTime()
        };

        foreach (var (area, tiles) in s.Areas)
        {
            dto.Areas[area] = tiles.Select(t =>
            {
                var (status, message) = Evaluate(s, t);
                return new OverallSafetyTileDto { Type = t.Type, Label = t.Label, Status = status, Message = message };
            }).ToList();
        }

        foreach (var sys in s.Systems)
        {
            dto.Systems.Add(new OverallSafetySystemDto
            {
                Type = sys.Type,
                Label = sys.Label,
                Live = Live(s, sys),
                Health = Health(s, sys.Health)
            });
        }
        return dto;
    }

    // Every tag of an area's tiles, with value and quality (null = unknown area).
    public List<OverallSafetyAreaTagDto>? GetAreaTags(string area)
    {
        var s = Settings();
        var key = s.Areas.Keys.FirstOrDefault(k => string.Equals(k, area, StringComparison.OrdinalIgnoreCase));
        if (key == null) return null;

        return s.Areas[key]
            .SelectMany(t => t.Tags)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(k =>
            {
                var tag = s.Tags.TryGetValue(k, out var cfg) ? cfg : new OverallSafetyTagSettings { Id = k, Name = k };
                var (state, stale) = _store.Get(tag.Id, s.StaleAfterSeconds);
                return new OverallSafetyAreaTagDto
                {
                    Name = string.IsNullOrEmpty(tag.Name) ? tag.Id : tag.Name,
                    TagId = tag.Id,
                    Value = state?.Value is double v ? Math.Round(v / Divisor(tag), 2) : null,
                    Quality = Quality(state, stale),
                    Received = state?.ReceivedUtc.ToLocalTime()
                };
            })
            .ToList();
    }

    // ---- checks ---------------------------------------------------------------------------------

    // Status "good" / "bad" / null (no data) + tile message. A tag with a known value that fails the
    // check makes it bad even if another tag has no data; otherwise any missing tag = no data.
    private (string? Status, string Message) Evaluate(OverallSafetySettings s, OverallSafetyCheckSettings check)
    {
        if (string.IsNullOrWhiteSpace(check.Check) || check.Tags.Count == 0) return (null, "");

        var anyBad = false;
        var anyMissing = false;
        var parts = new List<string>();

        foreach (var key in check.Tags)
        {
            var value = Value(s, key);
            if (value is null)
            {
                anyMissing = true;
                parts.Add("--");
                continue;
            }

            var v = value.Value;
            switch (check.Check.ToLowerInvariant())
            {
                case "pressure":   // ThingWorx: > 5 && < 8 bar
                    if (!(v > s.Hydrant.GoodAboveBar && v < s.Hydrant.GoodBelowBar)) anyBad = true;
                    parts.Add(v.ToString("0.0", CultureInfo.InvariantCulture) + " bar");
                    break;
                case "healthy":    // detector healthy flag must be true
                    if (v == 0) anyBad = true;
                    break;
                case "gas":
                    if (v > s.Gas.BadAbove) anyBad = true;
                    parts.Add(v.ToString("0.#", CultureInfo.InvariantCulture));
                    break;
                default:
                    anyMissing = true;
                    break;
            }
        }

        var status = anyBad ? "bad" : anyMissing ? null : "good";
        var message = check.Check.Equals("healthy", StringComparison.OrdinalIgnoreCase)
            ? (status == "good" ? "Healthy" : status == "bad" ? "Not healthy" : "")
            : string.Join(" & ", parts);
        return (status, status == null ? "" : message);
    }

    private string Live(OverallSafetySettings s, OverallSafetySystemSettings sys)
    {
        // No checks = system not connected to the app (ThingWorx: hard-coded OffLine cross).
        if (sys.Live.Count == 0) return "bad";
        var results = sys.Live.Select(c => Evaluate(s, c).Status).ToList();
        if (results.Any(r => r == "bad")) return "bad";
        if (results.Any(r => r == null)) return "unknown";
        return "good";
    }

    private string Health(OverallSafetySettings s, List<string> tagKeys)
    {
        if (tagKeys.Count == 0) return "bad";
        var qualities = tagKeys.Select(k =>
        {
            var tag = s.Tags.TryGetValue(k, out var cfg) ? cfg.Id : k;
            var (state, stale) = _store.Get(tag, s.StaleAfterSeconds);
            return Quality(state, stale);
        }).ToList();
        if (qualities.Any(q => q == "UNKNOWN")) return "unknown";
        if (qualities.All(q => q == "GOOD")) return "good";
        return "bad";
    }

    // Shown value of a tag, or null when it never arrived, is stale or Kepware reports bad quality.
    private double? Value(OverallSafetySettings s, string key)
    {
        if (!s.Tags.TryGetValue(key, out var tag)) return null;
        var (state, stale) = _store.Get(tag.Id, s.StaleAfterSeconds);
        if (state is null || stale || !state.Good || state.Value is null) return null;
        return state.Value.Value / Divisor(tag);
    }

    private static double Divisor(OverallSafetyTagSettings tag) => tag.Divisor == 0 ? 1 : tag.Divisor;

    private static string Quality(OverallSafetyTagStore.TagState? state, bool stale) =>
        state is null || stale ? "UNKNOWN" : state.Good ? "GOOD" : "BAD";
}
