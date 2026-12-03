using System.Globalization;
using System.Text.RegularExpressions;

namespace CivilEngineering.Agents.Offline;

/// <summary>A number found in a question, with the unit written after it.</summary>
/// <param name="Start">Start offset.</param>
/// <param name="End">End offset of the digits.</param>
/// <param name="Value">Parsed value.</param>
/// <param name="Unit">Recognised unit (lower case), or null.</param>
/// <param name="UnitEnd">End offset including the unit.</param>
internal sealed record NumberToken(int Start, int End, double Value, string? Unit, int UnitEnd);

/// <summary>
/// Deterministic reader of engineering questions in English and Indonesian: language guess, keywords, and numbers
/// with names and units ("intensitas 100 mm/jam", "C = 0,7", "kemiringan 1:500").
/// </summary>
internal sealed partial class QuestionText
{
    private static readonly string[] IndonesianWords =
    [
        "hitung", "berapa", "dengan", "untuk", "dan", "yang", "di", "ke", "dari", "debit", "luas", "kemiringan", "tentukan", "apa", "bagaimana", "jumlah", "periksa", "cek",
        "kolom", "balok", "pelat", "dinding", "jalan", "saluran", "curah", "hujan", "biaya", "arus", "lebar", "tebal", "perkerasan", "posisi", "matahari", "pada", "jam", "konversi",
        "ubah", "sebesar", "rencana", "lampu", "fase", "kapasitas", "estimasi", "bangunan", "gedung", "lantai", "tabrakan", "bentrok", "profil", "baja", "beton", "momen", "gempa", "situs", "tolong", "analisis", "analisa", "struktur", "ringkas", "ringkasan", "cari", "kurva", "dimensi", "ukuran", "tampilkan", "harga", "satuan", "spektrum", "peringkat", "waktu", "tulangan",
    ];

    private static readonly string[] EnglishWords =
        ["the", "what", "how", "for", "with", "and", "of", "is", "calculate", "compute", "find", "size", "check", "design", "at", "are", "many", "convert", "to", "in", "a", "an", "from"];

    // Units recognised after a number. A number whose unit does not belong to a parameter is never used for it.
    private static readonly string[] KnownUnits = new[]
    {
        "mm/jam", "mm/hour", "mm/hr", "mm/h", "m3/s", "m³/s", "m^3/s", "m3/detik", "m3/dt", "m³/detik", "m³/dt", "l/s", "lps", "l/detik", "liter/detik",
        "hektar", "hektare", "hectares", "hectare", "ha", "km2", "km²", "km^2", "m2", "m²", "m^2", "mm2", "mm²", "cm2", "m3", "m³",
        "knm", "kn.m", "kn·m", "kn-m", "kn m", "tm", "ton.m", "kn/m", "kn", "ton", "tf", "kgf", "kg", "mpa", "kgf/cm2", "kg/cm2", "psi", "ksi", "n", "nm",
        "km", "cm", "mm", "meter", "metre", "metres", "meters", "m", "menit", "minutes", "minute", "min", "detik", "seconds", "sec", "s", "jam", "hours", "hour", "h",
        "tahun", "years", "year", "yr", "%", "persen", "percent", "g", "pcu/h", "pcu/jam", "skr/jam", "smp/jam", "veh/h", "kend/jam", "vph",
        "juta", "jt", "million", "ribu", "thousand", "°", "deg", "derajat",
    }.OrderByDescending(u => u.Length).ToArray();

    private readonly List<NumberToken> _numbers = [];

    public QuestionText(string text)
    {
        Text = text.Trim();
        Lower = Text.ToLowerInvariant();
        IsIndonesian = LooksIndonesian(Lower);
        foreach (Match m in NumberRegex().Matches(Lower))
        {
            string digits = m.Value.TrimEnd('.', ',');
            if (!TryParse(digits, IsIndonesian, out double v)) continue;
            int end = m.Index + digits.Length;
            var (unit, unitEnd) = UnitAfter(end);
            _numbers.Add(new NumberToken(m.Index, end, v, unit, unitEnd));
        }
    }

    public string Text { get; }
    public string Lower { get; }
    public bool IsIndonesian { get; }
    public IReadOnlyList<NumberToken> Numbers => _numbers;

    /// <summary>True when the phrase occurs as whole words (an Indonesian "-nya" suffix is accepted).</summary>
    public bool Has(string phrase) => Occurrences(phrase).Any();

    /// <summary>True when any phrase occurs.</summary>
    public bool HasAny(params string[] phrases) => phrases.Any(Has);

    /// <summary>Number introduced by one of the names ("C = 0.7", "luas 12 ha"), converted with the unit table; null when absent.</summary>
    public (double Value, NumberToken Token)? Named(IReadOnlyList<string> names, IReadOnlyDictionary<string, double> units, ISet<int> used)
    {
        // Longest names first, so "runoff coefficient" wins over "c".
        foreach (string name in names.OrderByDescending(n => n.Length))
            foreach (var (start, end) in Occurrences(name))
            {
                var token = _numbers.FirstOrDefault(n => n.Start >= end);
                if (token is null || used.Contains(token.Start)) continue;
                string between = Lower[end..token.Start];
                if (!Connector().IsMatch(between)) continue;
                // A lone letter is only a symbol when written as one: "C 0.7" or "c = 0.7", not "a 5 m pipe".
                if (name.Length == 1 && !between.Contains('=') && !between.Contains(':') && !char.IsUpper(Text[start])) continue;
                if (Factor(token, units) is { } f) return (token.Value * f, token);
            }
        return null;
    }

    /// <summary>First unused number carrying one of the units.</summary>
    public (double Value, NumberToken Token)? ByUnit(IReadOnlyDictionary<string, double> units, ISet<int> used)
    {
        foreach (var t in _numbers)
            if (t.Unit is not null && !used.Contains(t.Start) && units.TryGetValue(t.Unit, out double f)) return (t.Value * f, t);
        return null;
    }

    /// <summary>The list of numbers after one of the names ("arus 700, 500 dan 300"); empty when absent.</summary>
    public double[] NamedList(params string[] names)
    {
        foreach (string name in names.OrderByDescending(n => n.Length))
            foreach (var (_, end) in Occurrences(name))
            {
                int i = _numbers.FindIndex(n => n.Start >= end);
                if (i < 0 || !Connector().IsMatch(Lower[end.._numbers[i].Start])) continue;
                var list = new List<double> { _numbers[i].Value };
                while (i + 1 < _numbers.Count && ListSeparator().IsMatch(Lower[_numbers[i].UnitEnd.._numbers[i + 1].Start])) list.Add(_numbers[++i].Value);
                return [.. list];
            }
        return [];
    }

    /// <summary>The longest run of at least five listed values, e.g. a rainfall series; empty when there is none.</summary>
    public double[] Series()
    {
        double[] best = [];
        foreach (Match m in SeriesRegex().Matches(Lower))
        {
            bool semicolons = m.Value.Contains(';');
            var parts = semicolons ? m.Value.Split(';') : m.Value.Split([',', ' ', '\t', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries);
            var values = new List<double>();
            foreach (string part in parts)
            {
                string p = DigitsOnly().Match(part).Value;
                if (p.Length > 0 && double.TryParse(semicolons ? p.Replace(',', '.') : p, NumberStyles.Float, CultureInfo.InvariantCulture, out double v)) values.Add(v);
            }
            if (values.Count >= 5 && values.Count > best.Length) best = [.. values];
        }
        return best;
    }

    /// <summary>A file path with the extension, quoted or bare; null when absent.</summary>
    public string? File(string extension)
    {
        string e = Regex.Escape(extension);
        var m = Regex.Match(Text, $"\"([^\"]+{e})\"|'([^']+{e})'|([^\\s\"']+{e})(?![\\w])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return !m.Success ? null : m.Groups.Cast<Group>().Skip(1).First(g => g.Success).Value;
    }

    /// <summary>Parses a number written the English or Indonesian way ("1,250.5", "1.250,5", "0,7").</summary>
    public static bool TryParse(string s, bool indonesian, out double value)
    {
        int dot = s.LastIndexOf('.'), comma = s.LastIndexOf(',');
        if (dot >= 0 && comma >= 0) s = dot > comma ? s.Replace(",", "", StringComparison.Ordinal) : s.Replace(".", "", StringComparison.Ordinal).Replace(',', '.');
        else if (comma >= 0) s = Grouped(s, ',') && (!indonesian || s.IndexOf(',') != comma) ? s.Replace(",", "", StringComparison.Ordinal) : s.Replace(',', '.');
        else if (dot >= 0 && Grouped(s, '.') && (indonesian || s.IndexOf('.') != dot)) s = s.Replace(".", "", StringComparison.Ordinal);
        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    // Thousands groups: 1.250 or 2.500.000, never 0.125.
    private static bool Grouped(string s, char separator)
    {
        var parts = s.TrimStart('-').Split(separator);
        return parts[0].Length is > 0 and <= 3 && parts[0][0] != '0' && parts.Skip(1).All(p => p.Length == 3);
    }

    private static double? Factor(NumberToken token, IReadOnlyDictionary<string, double> units) =>
        token.Unit is null ? 1 : units.TryGetValue(token.Unit, out double f) ? f : null;

    private IEnumerable<(int Start, int End)> Occurrences(string phrase)
    {
        for (int i = Lower.IndexOf(phrase, StringComparison.Ordinal); i >= 0; i = Lower.IndexOf(phrase, i + 1, StringComparison.Ordinal))
        {
            int end = i + phrase.Length;
            if (i > 0 && char.IsLetterOrDigit(Lower[i - 1])) continue;
            if (Lower.AsSpan(end).StartsWith("nya")) end += 3;
            if (end < Lower.Length && char.IsLetterOrDigit(Lower[end])) continue;
            yield return (i, end);
        }
    }

    private (string? Unit, int End) UnitAfter(int end)
    {
        int i = end;
        while (i < Lower.Length && Lower[i] == ' ') i++;
        foreach (string u in KnownUnits)
        {
            if (string.CompareOrdinal(Lower, i, u, 0, u.Length) != 0) continue;
            int after = i + u.Length;
            if (after < Lower.Length && (char.IsLetterOrDigit(Lower[after]) || Lower[after] is '\'' or '=')) continue;
            // "n = 0.015" or "s 0.002" after a plain number introduces the next symbol, it is not a unit.
            if (u.Length == 1 && i > end && NextSymbol().IsMatch(Lower[after..])) continue;
            return (u, after);
        }
        return (null, end);
    }

    private static bool LooksIndonesian(string lower)
    {
        var words = WordRegex().Matches(lower).Select(m => m.Value).ToList();
        return words.Count(w => IndonesianWords.Contains(w)) > words.Count(w => EnglishWords.Contains(w));
    }

    [GeneratedRegex(@"(?<![\w.,])-?\d[\d.,]*")]
    private static partial Regex NumberRegex();

    [GeneratedRegex(@"^[\s=:≈~(]*(?:(?:sebesar|adalah|yaitu|rencana|sekitar|nilai|ultimate|terfaktor|factored|is|of|are|about|at|value|max|=|:)[\s=:]*)*$")]
    private static partial Regex Connector();

    [GeneratedRegex(@"^\s*(?:[,;/&+]\s*(?:dan|and)?|dan|and)\s*$")]
    private static partial Regex ListSeparator();

    [GeneratedRegex(@"\d+(?:[.,]\d+)?\s*(?:mm)?(?:\s*;\s*\d+(?:[.,]\d+)?\s*(?:mm)?){4,}|\d+(?:\.\d+)?(?:\s*(?:mm)?\s*(?:,|\s)\s*(?:(?:dan|and)\s+)?\d+(?:\.\d+)?){4,}")]
    private static partial Regex SeriesRegex();

    [GeneratedRegex(@"\d+(?:[.,]\d+)?")]
    private static partial Regex DigitsOnly();

    [GeneratedRegex(@"^\s*[=:]|^\s+-?\d")]
    private static partial Regex NextSymbol();

    [GeneratedRegex("[a-z]+")]
    private static partial Regex WordRegex();
}
