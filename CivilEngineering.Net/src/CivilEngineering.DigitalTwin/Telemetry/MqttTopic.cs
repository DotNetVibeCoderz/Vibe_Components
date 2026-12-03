namespace CivilEngineering.DigitalTwin.Telemetry;

/// <summary>
/// MQTT topic name / topic filter rules from MQTT 3.1.1 (OASIS Standard) §4.7:
/// '/' separates levels, '+' matches exactly one level, '#' matches the parent level and any number of
/// child levels and must be the last character; wildcards must occupy a whole level; topics beginning
/// with '$' are not matched by filters beginning with a wildcard (§4.7.2).
/// </summary>
public static class MqttTopic
{
    /// <summary>Returns true when <paramref name="filter"/> is a valid topic filter.</summary>
    public static bool IsValidFilter(string? filter)
    {
        if (string.IsNullOrEmpty(filter) || filter.Length > 65535 || filter.Contains('\0')) return false;
        for (int i = 0; i < filter.Length; i++)
        {
            char c = filter[i];
            if (c == '#')
            {
                if (i != filter.Length - 1) return false;
                if (i > 0 && filter[i - 1] != '/') return false;
            }
            else if (c == '+')
            {
                if (i > 0 && filter[i - 1] != '/') return false;
                if (i < filter.Length - 1 && filter[i + 1] != '/') return false;
            }
        }
        return true;
    }

    /// <summary>Returns true when <paramref name="topic"/> is a valid topic name (no wildcards).</summary>
    public static bool IsValidTopic(string? topic) =>
        !string.IsNullOrEmpty(topic) && topic.Length <= 65535 && topic.AsSpan().IndexOfAny('+', '#', '\0') < 0;

    /// <summary>
    /// Matches a topic name against a filter without allocating. Both arguments are assumed valid.
    /// </summary>
    public static bool Matches(ReadOnlySpan<char> filter, ReadOnlySpan<char> topic)
    {
        if (topic.Length > 0 && topic[0] == '$' && filter.Length > 0 && (filter[0] == '+' || filter[0] == '#'))
            return false;

        while (true)
        {
            int fSep = filter.IndexOf('/');
            var fLevel = fSep < 0 ? filter : filter[..fSep];

            if (fLevel.Length == 1 && fLevel[0] == '#') return true; // matches remaining levels incl. none

            int tSep = topic.IndexOf('/');
            var tLevel = tSep < 0 ? topic : topic[..tSep];

            if (!(fLevel.Length == 1 && fLevel[0] == '+') && !fLevel.SequenceEqual(tLevel)) return false;

            if (fSep < 0 && tSep < 0) return true; // both exhausted
            if (tSep < 0)
            {
                // Topic exhausted: only "x/#" style remainder matches ("sport/#" matches "sport").
                var rest = filter[(fSep + 1)..];
                return rest.Length == 1 && rest[0] == '#';
            }
            if (fSep < 0) return false; // filter exhausted but topic has more levels
            filter = filter[(fSep + 1)..];
            topic = topic[(tSep + 1)..];
        }
    }

    /// <summary>String overload of <see cref="Matches(ReadOnlySpan{char}, ReadOnlySpan{char})"/>.</summary>
    public static bool Matches(string filter, string topic) => Matches(filter.AsSpan(), topic.AsSpan());
}
