using System.Globalization;
using System.Text;

namespace CivilEngineering.BIM.Step;

/// <summary>Kind of an ISO 10303-21 parameter value.</summary>
public enum StepValueKind : byte
{
    /// <summary><c>$</c>: unset optional attribute.</summary>
    Null,

    /// <summary><c>*</c>: value derived in a supertype.</summary>
    Derived,

    Integer,
    Real,

    /// <summary>Decoded string (escapes resolved).</summary>
    String,

    /// <summary>Enumeration or boolean/logical literal, without the dots (e.g. <c>T</c>, <c>ELEMENT</c>).</summary>
    Enum,

    /// <summary>Entity instance reference <c>#123</c>.</summary>
    Reference,

    /// <summary>Aggregate <c>( … )</c>.</summary>
    List,

    /// <summary>Typed value such as <c>IFCLABEL('x')</c>.</summary>
    Typed,

    /// <summary>Binary literal <c>"…"</c> kept as its hexadecimal text.</summary>
    Binary,
}

/// <summary>
/// A single ISO 10303-21:2016 parameter value (§12.2): null, derived, integer, real, string, enumeration,
/// entity reference, list, typed value or binary. Compact 24-byte struct; aggregates hold arrays.
/// </summary>
public readonly struct StepValue : IEquatable<StepValue>
{
    private readonly object? _obj;
    private readonly long _bits;

    private StepValue(StepValueKind kind, long bits, object? obj)
    {
        Kind = kind;
        _bits = bits;
        _obj = obj;
    }

    public StepValueKind Kind { get; }

    public static readonly StepValue Null = new(StepValueKind.Null, 0, null);
    public static readonly StepValue Derived = new(StepValueKind.Derived, 0, null);

    public static StepValue Integer(long value) => new(StepValueKind.Integer, value, null);
    public static StepValue Real(double value) => new(StepValueKind.Real, BitConverter.DoubleToInt64Bits(value), null);
    public static StepValue String(string value) => new(StepValueKind.String, 0, value ?? throw new ArgumentNullException(nameof(value)));

    /// <summary>Enumeration literal without dots, upper case (e.g. "ELEMENT").</summary>
    public static StepValue Enum(string value) => new(StepValueKind.Enum, 0, value.ToUpperInvariant());

    public static StepValue Bool(bool value) => Enum(value ? "T" : "F");
    public static StepValue Ref(int id) => id > 0 ? new(StepValueKind.Reference, id, null) : throw new ArgumentOutOfRangeException(nameof(id), "Entity ids are positive.");
    public static StepValue List(params StepValue[] items) => new(StepValueKind.List, 0, items);
    public static StepValue List(IEnumerable<StepValue> items) => new(StepValueKind.List, 0, items.ToArray());

    /// <summary>List of references.</summary>
    public static StepValue Refs(IEnumerable<int> ids) => List(ids.Select(Ref));

    /// <summary>List of reals.</summary>
    public static StepValue Reals(params double[] values) => List(values.Select(Real));

    /// <summary>Typed value, e.g. <c>Typed("IFCLABEL", "Wall")</c>.</summary>
    public static StepValue Typed(string typeName, StepValue inner) =>
        new(StepValueKind.Typed, 0, new StepTyped(typeName.ToUpperInvariant(), inner));

    public static StepValue Binary(string hex) => new(StepValueKind.Binary, 0, hex);

    public static implicit operator StepValue(long v) => Integer(v);
    public static implicit operator StepValue(int v) => Integer(v);
    public static implicit operator StepValue(double v) => Real(v);
    public static implicit operator StepValue(string? v) => v is null ? Null : String(v);
    public static implicit operator StepValue(bool v) => Bool(v);

    /// <summary>True for <c>$</c> and <c>*</c>.</summary>
    public bool IsNull => Kind is StepValueKind.Null or StepValueKind.Derived;

    public bool IsReference => Kind == StepValueKind.Reference;
    public bool IsList => Kind == StepValueKind.List;
    public bool IsNumber => Kind is StepValueKind.Integer or StepValueKind.Real;

    /// <summary>Integer value (reals are truncated).</summary>
    /// <exception cref="InvalidCastException">Not numeric.</exception>
    public long AsLong() => Kind switch
    {
        StepValueKind.Integer => _bits,
        StepValueKind.Real => (long)BitConverter.Int64BitsToDouble(_bits),
        StepValueKind.Typed => ((StepTyped)_obj!).Value.AsLong(),
        _ => throw Cast("integer"),
    };

    public int AsInt() => checked((int)AsLong());

    /// <summary>Numeric value (integers widen; typed values unwrap).</summary>
    /// <exception cref="InvalidCastException">Not numeric.</exception>
    public double AsDouble() => Kind switch
    {
        StepValueKind.Real => BitConverter.Int64BitsToDouble(_bits),
        StepValueKind.Integer => _bits,
        StepValueKind.Typed => ((StepTyped)_obj!).Value.AsDouble(),
        _ => throw Cast("number"),
    };

    /// <summary>Numeric value or <paramref name="fallback"/> when null or non-numeric.</summary>
    public double AsDouble(double fallback) => Kind switch
    {
        StepValueKind.Real or StepValueKind.Integer => AsDouble(),
        StepValueKind.Typed when ((StepTyped)_obj!).Value.IsNumber => AsDouble(),
        _ => fallback,
    };

    /// <summary>String value (typed values unwrap); null for <c>$</c>.</summary>
    /// <exception cref="InvalidCastException">Not a string.</exception>
    public string? AsString() => Kind switch
    {
        StepValueKind.String => (string)_obj!,
        StepValueKind.Null or StepValueKind.Derived => null,
        StepValueKind.Typed => ((StepTyped)_obj!).Value.AsString(),
        _ => throw Cast("string"),
    };

    /// <summary>Enumeration literal (no dots), null for <c>$</c>.</summary>
    public string? AsEnum() => Kind switch
    {
        StepValueKind.Enum => (string)_obj!,
        StepValueKind.Null or StepValueKind.Derived => null,
        StepValueKind.Typed => ((StepTyped)_obj!).Value.AsEnum(),
        _ => throw Cast("enumeration"),
    };

    /// <summary>Boolean/logical: .T./.TRUE. → true, .F./.FALSE. → false, .U./$ → null.</summary>
    public bool? AsBool() => Kind switch
    {
        StepValueKind.Enum => (string)_obj! switch { "T" or "TRUE" => true, "F" or "FALSE" => false, _ => null },
        StepValueKind.Typed => ((StepTyped)_obj!).Value.AsBool(),
        _ => null,
    };

    /// <summary>Referenced entity id.</summary>
    /// <exception cref="InvalidCastException">Not a reference.</exception>
    public int AsRef() => Kind == StepValueKind.Reference ? (int)_bits : throw Cast("reference");

    public bool TryGetRef(out int id)
    {
        id = Kind == StepValueKind.Reference ? (int)_bits : 0;
        return id != 0;
    }

    /// <summary>List items; empty for null values and non-lists.</summary>
    public IReadOnlyList<StepValue> AsList() => Kind switch
    {
        StepValueKind.List => (StepValue[])_obj!,
        StepValueKind.Typed => ((StepTyped)_obj!).Value.AsList(),
        _ => [],
    };

    /// <summary>Type name of a typed value (e.g. "IFCLABEL"); null otherwise.</summary>
    public string? TypeName => Kind == StepValueKind.Typed ? ((StepTyped)_obj!).Type : null;

    /// <summary>Inner value of a typed value; the value itself otherwise.</summary>
    public StepValue Unwrapped => Kind == StepValueKind.Typed ? ((StepTyped)_obj!).Value : this;

    /// <summary>Plain CLR value: null, long, double, string, bool (for logical enums), string (other enums), int (references as id), object?[] lists.</summary>
    public object? ToClr() => Kind switch
    {
        StepValueKind.Null or StepValueKind.Derived => null,
        StepValueKind.Integer => _bits,
        StepValueKind.Real => BitConverter.Int64BitsToDouble(_bits),
        StepValueKind.String or StepValueKind.Binary => (string)_obj!,
        StepValueKind.Enum => AsBool() is bool b ? b : (string)_obj!,
        StepValueKind.Reference => (int)_bits,
        StepValueKind.List => ((StepValue[])_obj!).Select(v => v.ToClr()).ToArray(),
        StepValueKind.Typed => ((StepTyped)_obj!).Value.ToClr(),
        _ => null,
    };

    private InvalidCastException Cast(string expected) => new($"STEP value {this} ({Kind}) is not a {expected}.");

    /// <summary>ISO 10303-21 encoding of the value.</summary>
    public override string ToString()
    {
        var sb = new StringBuilder();
        WriteTo(sb);
        return sb.ToString();
    }

    /// <summary>Appends the ISO 10303-21 encoding (strings escaped per §6.4.3, reals always with a decimal point).</summary>
    public void WriteTo(StringBuilder sb)
    {
        switch (Kind)
        {
            case StepValueKind.Null: sb.Append('$'); break;
            case StepValueKind.Derived: sb.Append('*'); break;
            case StepValueKind.Integer: sb.Append(_bits.ToString(CultureInfo.InvariantCulture)); break;
            case StepValueKind.Real: AppendReal(sb, BitConverter.Int64BitsToDouble(_bits)); break;
            case StepValueKind.String: AppendString(sb, (string)_obj!); break;
            case StepValueKind.Enum: sb.Append('.').Append((string)_obj!).Append('.'); break;
            case StepValueKind.Reference: sb.Append('#').Append(_bits.ToString(CultureInfo.InvariantCulture)); break;
            case StepValueKind.Binary: sb.Append('"').Append((string)_obj!).Append('"'); break;
            case StepValueKind.List:
            {
                sb.Append('(');
                var items = (StepValue[])_obj!;
                for (int i = 0; i < items.Length; i++)
                {
                    if (i > 0) sb.Append(',');
                    items[i].WriteTo(sb);
                }
                sb.Append(')');
                break;
            }
            case StepValueKind.Typed:
            {
                var t = (StepTyped)_obj!;
                sb.Append(t.Type).Append('(');
                t.Value.WriteTo(sb);
                sb.Append(')');
                break;
            }
        }
    }

    /// <summary>Writes a real with the mandatory decimal point (e.g. <c>1.</c>, <c>2.5E-05</c>).</summary>
    internal static void AppendReal(StringBuilder sb, double v)
    {
        if (!double.IsFinite(v)) throw new ArgumentException("STEP cannot encode NaN or infinity.");
        string s = v.ToString("R", CultureInfo.InvariantCulture);
        int e = s.IndexOfAny(['E', 'e']);
        string mantissa = e >= 0 ? s[..e] : s;
        string exponent = e >= 0 ? s[e..].ToUpperInvariant() : "";
        if (!mantissa.Contains('.')) mantissa += ".";
        sb.Append(mantissa).Append(exponent);
    }

    /// <summary>Writes a quoted string: <c>'</c> doubled, <c>\</c> doubled, non-ASCII as <c>\X2\…\X0\</c> (UCS-2, surrogate pairs via <c>\X4\</c>).</summary>
    internal static void AppendString(StringBuilder sb, string s)
    {
        sb.Append('\'');
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '\'') sb.Append("''");
            else if (c == '\\') sb.Append("\\\\");
            else if (c >= 0x20 && c < 0x7F) sb.Append(c);
            else
            {
                // Group a run of non-ASCII characters into one \X2\ or \X4\ block.
                bool astral = char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]);
                if (astral)
                {
                    sb.Append("\\X4\\");
                    while (i + 1 < s.Length && char.IsHighSurrogate(s[i]) && char.IsLowSurrogate(s[i + 1]))
                    {
                        sb.Append(char.ConvertToUtf32(s[i], s[i + 1]).ToString("X8", CultureInfo.InvariantCulture));
                        i += 2;
                    }
                    i--;
                    sb.Append("\\X0\\");
                }
                else
                {
                    sb.Append("\\X2\\");
                    while (i < s.Length && (s[i] < 0x20 || s[i] >= 0x7F) && !char.IsSurrogate(s[i]))
                    {
                        sb.Append(((int)s[i]).ToString("X4", CultureInfo.InvariantCulture));
                        i++;
                    }
                    i--;
                    sb.Append("\\X0\\");
                }
            }
        }
        sb.Append('\'');
    }

    public bool Equals(StepValue other)
    {
        if (Kind != other.Kind || _bits != other._bits) return false;
        return Kind switch
        {
            StepValueKind.List => ((StepValue[])_obj!).AsSpan().SequenceEqual((StepValue[])other._obj!),
            StepValueKind.Typed => ((StepTyped)_obj!).Equals((StepTyped)other._obj!),
            _ => Equals(_obj, other._obj),
        };
    }

    public override bool Equals(object? obj) => obj is StepValue v && Equals(v);
    public override int GetHashCode() => HashCode.Combine(Kind, _bits, Kind == StepValueKind.List ? ((StepValue[])_obj!).Length : _obj?.GetHashCode() ?? 0);
    public static bool operator ==(StepValue a, StepValue b) => a.Equals(b);
    public static bool operator !=(StepValue a, StepValue b) => !a.Equals(b);

    private sealed record StepTyped(string Type, StepValue Value);
}
