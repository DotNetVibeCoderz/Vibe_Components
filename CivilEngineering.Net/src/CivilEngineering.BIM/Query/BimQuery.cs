using System.Collections;
using System.Globalization;
using System.Text;
using CivilEngineering.BIM.Ifc;

namespace CivilEngineering.BIM.Query;

/// <summary>Comparison operators of the query engine.</summary>
public enum QueryOperator
{
    Equal,
    NotEqual,
    Less,
    LessOrEqual,
    Greater,
    GreaterOrEqual,

    /// <summary>Case-insensitive substring match on the text form (<c>~=</c>).</summary>
    Contains,

    /// <summary>The property exists (any value).</summary>
    Exists,
}

/// <summary>
/// Immutable, composable query over BIM elements. Each method returns a new query; enumerate it or
/// call <see cref="ToList"/> to evaluate.
/// </summary>
/// <example>
/// <code>
/// var externalWalls = model.Query().OfType("IfcWall").InStorey("Level 1")
///     .WhereProperty("Pset_WallCommon", "IsExternal", true).ToList();
/// </code>
/// </example>
public sealed class BimQuery : IEnumerable<BimElement>
{
    private readonly IfcModel _model;
    private readonly IEnumerable<BimElement> _source;

    internal BimQuery(IfcModel model, IEnumerable<BimElement> source)
    {
        _model = model;
        _source = source;
    }

    /// <summary>Elements of the type or its subtypes (e.g. "IfcBuildingElement", "IfcFlowSegment").</summary>
    public BimQuery OfType(string ifcType, bool includeSubtypes = true)
    {
        string key = IfcTypes.Key(ifcType);
        return new(_model, _source.Where(e => includeSubtypes ? IfcTypes.IsSubtypeOf(e.TypeKey, key) : e.TypeKey == key));
    }

    /// <summary>Elements of any of the types (with subtypes).</summary>
    public BimQuery OfTypes(params string[] ifcTypes) =>
        new(_model, _source.Where(e => ifcTypes.Any(t => IfcTypes.IsSubtypeOf(e.TypeKey, t))));

    /// <summary>Elements whose storey name (or GlobalId) equals <paramref name="storey"/> (case-insensitive).</summary>
    public BimQuery InStorey(string storey) =>
        new(_model, _source.Where(e => e.Storey is { } s &&
            (string.Equals(s.Name, storey, StringComparison.OrdinalIgnoreCase) || s.GlobalId == storey)));

    /// <summary>Elements whose property (set "*" = any set) compares to <paramref name="value"/>.</summary>
    public BimQuery WhereProperty(string propertySet, string name, object? value, QueryOperator op = QueryOperator.Equal) =>
        new(_model, _source.Where(e => e.TryGetProperty(propertySet, name, out var v) && QueryComparer.Compare(v, op, value)));

    /// <summary>Elements that have the property (any value).</summary>
    public BimQuery HasProperty(string propertySet, string name) =>
        new(_model, _source.Where(e => e.TryGetProperty(propertySet, name, out _)));

    /// <summary>Elements with a material whose name contains <paramref name="material"/> (case-insensitive).</summary>
    public BimQuery WithMaterial(string material) =>
        new(_model, _source.Where(e => e.Materials.Any(m => m.Contains(material, StringComparison.OrdinalIgnoreCase))));

    /// <summary>Elements whose name contains the text (case-insensitive).</summary>
    public BimQuery NameContains(string text) =>
        new(_model, _source.Where(e => e.Name?.Contains(text, StringComparison.OrdinalIgnoreCase) == true));

    /// <summary>Arbitrary predicate.</summary>
    public BimQuery Where(Func<BimElement, bool> predicate) => new(_model, _source.Where(predicate));

    /// <summary>Evaluates the query.</summary>
    public IReadOnlyList<BimElement> ToList() => _source.ToList();

    /// <summary>Number of matching elements.</summary>
    public int Count() => _source.Count();

    /// <summary>Matching elements grouped by canonical IFC type with counts, sorted by count.</summary>
    public IReadOnlyList<(string IfcType, int Count)> CountByType() =>
        _source.GroupBy(e => e.IfcType).Select(g => (g.Key, g.Count())).OrderByDescending(x => x.Item2).ThenBy(x => x.Key).ToList();

    public IEnumerator<BimElement> GetEnumerator() => _source.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

internal static class QueryComparer
{
    public static bool Compare(object? actual, QueryOperator op, object? expected)
    {
        if (op == QueryOperator.Exists) return true;
        if (actual is object?[] arr) return arr.Any(a => Compare(a, op, expected));
        if (op == QueryOperator.Contains)
            return actual is not null && Text(actual).Contains(Text(expected), StringComparison.OrdinalIgnoreCase);
        int? c = CompareValues(actual, expected);
        return op switch
        {
            QueryOperator.Equal => c == 0,
            QueryOperator.NotEqual => c != 0,
            QueryOperator.Less => c < 0,
            QueryOperator.LessOrEqual => c <= 0,
            QueryOperator.Greater => c > 0,
            QueryOperator.GreaterOrEqual => c >= 0,
            _ => false,
        };
    }

    private static int? CompareValues(object? a, object? b)
    {
        if (a is null || b is null) return a is null && b is null ? 0 : null;
        if (ToDouble(a) is double da && ToDouble(b) is double db)
            return Math.Abs(da - db) <= 1e-9 * Math.Max(1, Math.Max(Math.Abs(da), Math.Abs(db))) ? 0 : da.CompareTo(db);
        if (ToBool(a) is bool ba && ToBool(b) is bool bb) return ba == bb ? 0 : ba ? 1 : -1;
        return string.Compare(Text(a), Text(b), StringComparison.OrdinalIgnoreCase);
    }

    private static double? ToDouble(object o) => o switch
    {
        double d => d,
        float f => f,
        long l => l,
        int i => i,
        decimal m => (double)m,
        string s when double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) => v,
        _ => null,
    };

    private static bool? ToBool(object o) => o switch
    {
        bool b => b,
        string s when s.Equals("true", StringComparison.OrdinalIgnoreCase) || s is "T" or ".T." => true,
        string s when s.Equals("false", StringComparison.OrdinalIgnoreCase) || s is "F" or ".F." => false,
        _ => null,
    };

    private static string Text(object? o) => o switch
    {
        null => "",
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => o.ToString() ?? "",
    };
}

/// <summary>
/// Text query language for BIM elements.
/// <code>
/// query     := selector ( ',' selector )*                       union of selectors
/// selector  := TYPE ( '[' condition ( ('&amp;' | 'and') condition )* ']' )*
/// TYPE      := IFC entity name (subtypes included) | '*'
/// condition := path ( op value )?                               no operator = "exists"
/// path      := Pset.Property | *.Property | Name | GlobalId | Storey | Material | ObjectType | Tag | PredefinedType | Type
/// op        := = | != | &lt; | &lt;= | &gt; | &gt;= | ~=          ~= is case-insensitive "contains"
/// value     := number | true | false | 'text' | "text" | bare-word
/// </code>
/// Examples: <c>IfcWall[Pset_WallCommon.IsExternal=true]</c>,
/// <c>IfcBeam[Storey='Level 2'][Qto_BeamBaseQuantities.Length&gt;5]</c>, <c>IfcDuctSegment, IfcPipeSegment</c>.
/// </summary>
public static class QueryLanguage
{
    private static readonly string[] Attributes = ["Name", "GlobalId", "Storey", "Material", "ObjectType", "Tag", "PredefinedType", "Type", "Description"];

    /// <summary>Parses and runs a query against a model.</summary>
    /// <exception cref="FormatException">Syntax error (message gives the character position).</exception>
    public static IReadOnlyList<BimElement> Execute(IfcModel model, string query)
    {
        ArgumentNullException.ThrowIfNull(model);
        var selectors = Parse(query);
        var result = new List<BimElement>();
        var seen = new HashSet<int>();
        foreach (var sel in selectors)
            foreach (var e in Apply(model.Query(), sel))
                if (seen.Add(e.Id)) result.Add(e);
        result.Sort((a, b) => a.Id.CompareTo(b.Id));
        return result;
    }

    /// <summary>Parsed selector: type and conditions.</summary>
    /// <param name="Type">IFC type or "*".</param>
    /// <param name="Conditions">Conditions combined with AND.</param>
    public sealed record Selector(string Type, IReadOnlyList<Condition> Conditions);

    /// <summary>Parsed condition.</summary>
    /// <param name="Set">Property set name, "*" for any set, or null for an element attribute.</param>
    /// <param name="Name">Property or attribute name.</param>
    /// <param name="Operator">Comparison operator.</param>
    /// <param name="Value">Literal (double, bool or string), or null for <see cref="QueryOperator.Exists"/>.</param>
    public sealed record Condition(string? Set, string Name, QueryOperator Operator, object? Value);

    /// <summary>Parses a query into selectors.</summary>
    /// <exception cref="FormatException">Syntax error.</exception>
    public static IReadOnlyList<Selector> Parse(string query)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(query);
        var p = new Parser(query);
        var list = new List<Selector> { p.Selector() };
        while (p.TryConsume(',')) list.Add(p.Selector());
        p.SkipWs();
        if (!p.AtEnd) throw p.Error("Unexpected text");
        return list;
    }

    private static BimQuery Apply(BimQuery q, Selector s)
    {
        if (s.Type != "*") q = q.OfType(s.Type);
        foreach (var c in s.Conditions)
        {
            var cond = c;
            if (cond.Set is not null) q = cond.Operator == QueryOperator.Exists ? q.HasProperty(cond.Set, cond.Name) : q.WhereProperty(cond.Set, cond.Name, cond.Value, cond.Operator);
            else q = q.Where(e => QueryComparer.Compare(AttributeValue(e, cond.Name), cond.Operator, cond.Value) && (cond.Operator != QueryOperator.Exists || AttributeValue(e, cond.Name) is not null));
        }
        return q;
    }

    private static object? AttributeValue(BimElement e, string name) => name.ToLowerInvariant() switch
    {
        "name" => e.Name,
        "globalid" => e.GlobalId,
        "storey" => e.StoreyName,
        "material" => e.Materials.Count == 0 ? null : e.Materials.ToArray<object?>(),
        "objecttype" => e.ObjectType,
        "tag" => e.Tag,
        "predefinedtype" => e.PredefinedType,
        "type" => e.IfcType,
        "description" => e.Description,
        _ => null,
    };

    private sealed class Parser(string text)
    {
        private int _pos;

        public bool AtEnd => _pos >= text.Length;

        public FormatException Error(string message) => new($"{message} at position {_pos + 1} in query \"{text}\".");

        public void SkipWs()
        {
            while (_pos < text.Length && char.IsWhiteSpace(text[_pos])) _pos++;
        }

        public bool TryConsume(char c)
        {
            SkipWs();
            if (_pos < text.Length && text[_pos] == c) { _pos++; return true; }
            return false;
        }

        public Selector Selector()
        {
            SkipWs();
            string type = TryConsume('*') ? "*" : Identifier("IFC type");
            var conds = new List<Condition>();
            while (TryConsume('['))
            {
                conds.Add(ParseCondition());
                while (true)
                {
                    SkipWs();
                    if (TryConsume('&')) { TryConsume('&'); conds.Add(ParseCondition()); continue; }
                    if (MatchWord("and")) { conds.Add(ParseCondition()); continue; }
                    break;
                }
                if (!TryConsume(']')) throw Error("Expected ']'");
            }
            return new Selector(type, conds);
        }

        private Condition ParseCondition()
        {
            SkipWs();
            string first = TryConsume('*') ? "*" : Identifier("property name");
            string? set = null;
            string name = first;
            if (TryConsume('.'))
            {
                set = first;
                name = Identifier("property name");
            }
            else if (first == "*") throw Error("'*' must be followed by '.Property'");
            else if (!Attributes.Contains(first, StringComparer.OrdinalIgnoreCase))
                set = "*"; // bare property name: search every set
            SkipWs();
            QueryOperator op;
            if (Match("!=")) op = QueryOperator.NotEqual;
            else if (Match("<=")) op = QueryOperator.LessOrEqual;
            else if (Match(">=")) op = QueryOperator.GreaterOrEqual;
            else if (Match("~=")) op = QueryOperator.Contains;
            else if (Match("=")) op = QueryOperator.Equal;
            else if (Match("<")) op = QueryOperator.Less;
            else if (Match(">")) op = QueryOperator.Greater;
            else return new Condition(set, name, QueryOperator.Exists, null);
            return new Condition(set, name, op, Value());
        }

        private object? Value()
        {
            SkipWs();
            if (AtEnd) throw Error("Expected a value");
            char c = text[_pos];
            if (c is '\'' or '"')
            {
                _pos++;
                var sb = new StringBuilder();
                while (true)
                {
                    if (AtEnd) throw Error("Unterminated string");
                    if (text[_pos] == c)
                    {
                        if (_pos + 1 < text.Length && text[_pos + 1] == c) { sb.Append(c); _pos += 2; continue; }
                        _pos++;
                        break;
                    }
                    sb.Append(text[_pos++]);
                }
                return sb.ToString();
            }
            int start = _pos;
            while (_pos < text.Length && text[_pos] is not (']' or '&' or ',') && !char.IsWhiteSpace(text[_pos])) _pos++;
            string word = text[start.._pos];
            if (word.Length == 0) throw Error("Expected a value");
            if (word.Equals("true", StringComparison.OrdinalIgnoreCase)) return true;
            if (word.Equals("false", StringComparison.OrdinalIgnoreCase)) return false;
            if (word.Equals("null", StringComparison.OrdinalIgnoreCase)) return null;
            if (double.TryParse(word, NumberStyles.Float, CultureInfo.InvariantCulture, out double d)) return d;
            return word;
        }

        private string Identifier(string what)
        {
            SkipWs();
            int start = _pos;
            while (_pos < text.Length && (char.IsLetterOrDigit(text[_pos]) || text[_pos] is '_' or '-')) _pos++;
            if (_pos == start) throw Error($"Expected {what}");
            return text[start.._pos];
        }

        private bool Match(string token)
        {
            if (string.CompareOrdinal(text, _pos, token, 0, token.Length) == 0) { _pos += token.Length; return true; }
            return false;
        }

        private bool MatchWord(string word)
        {
            SkipWs();
            if (_pos + word.Length <= text.Length && string.Compare(text, _pos, word, 0, word.Length, StringComparison.OrdinalIgnoreCase) == 0
                && (_pos + word.Length == text.Length || char.IsWhiteSpace(text[_pos + word.Length])))
            {
                _pos += word.Length;
                return true;
            }
            return false;
        }
    }
}
