using ControlTower.Models;

namespace ControlTower.Services;

// Latest value + Kepware quality of every Overall Safety tag, kept per tag (the Fire Hydrant /
// Gas Leak stores drop q:false values and keep no per-tag quality, which ThingWorx's HEALTH
// column and tag pop-up need - GetPropertyValuesVTQ). Filled by OverallSafetyOpcUaFeed (topic =
// its fixed source name; kept from the MQTT version, where staleness was per topic), read by
// OverallSafetyService. In memory only.
public class OverallSafetyTagStore
{
    public record TagState(double? Value, bool Good, string Topic, DateTime ReceivedUtc);

    private readonly object _lock = new();
    private readonly Dictionary<string, TagState> _tags = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTime> _topicReceivedUtc = new(StringComparer.OrdinalIgnoreCase);
    private DateTime? _lastReceivedUtc;

    public DateTime? LastReceivedUtc
    {
        get { lock (_lock) { return _lastReceivedUtc; } }
    }

    public void Update(string topic, OverallSafetyKepwarePayload payload)
    {
        var now = DateTime.UtcNow;
        lock (_lock)
        {
            foreach (var v in payload.Values)
            {
                if (string.IsNullOrEmpty(v.Id)) continue;
                double? value = KepwareValueParser.TryParseDouble(v.V, out var d) ? d : null;
                // A bad-quality tag may arrive as "v":"" - keep the last value, mark it BAD.
                if (value is null && _tags.TryGetValue(v.Id, out var old)) value = old.Value;
                _tags[v.Id] = new TagState(value, v.Q, topic, now);
            }
            _topicReceivedUtc[topic] = now;
            _lastReceivedUtc = now;
        }
    }

    // Tag state, or null when the tag never arrived. Stale = its topic has delivered nothing for
    // staleAfterSeconds (Kepware may only publish changes, so a quiet tag alone isn't stale).
    public (TagState? State, bool Stale) Get(string tagId, int staleAfterSeconds)
    {
        lock (_lock)
        {
            if (!_tags.TryGetValue(tagId, out var s)) return (null, true);
            var topicAt = _topicReceivedUtc.TryGetValue(s.Topic, out var t) ? t : s.ReceivedUtc;
            return (s, (DateTime.UtcNow - topicAt).TotalSeconds > staleAfterSeconds);
        }
    }
}
