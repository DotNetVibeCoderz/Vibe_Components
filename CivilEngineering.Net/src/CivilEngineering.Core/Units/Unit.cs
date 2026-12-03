using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Globalization;

namespace CivilEngineering.Core.Units;

/// <summary>
/// A unit of measure: a scale factor to SI, an optional offset (temperatures only) and a dimension.
/// Compound units are parsed from text such as <c>kN/m^2</c>, <c>kN*m</c>, <c>kgf/cm2</c> or <c>m3/s</c>.
/// </summary>
public sealed record Unit(string Symbol, double ToSiFactor, Dimension Dimension, double ToSiOffset = 0)
{
    private static readonly ConcurrentDictionary<string, Unit> ParseCache = new(StringComparer.Ordinal);

    /// <summary>Converts a value in this unit to the SI coherent unit.</summary>
    public double ToSi(double value) => value * ToSiFactor + ToSiOffset;

    /// <summary>Converts a value in the SI coherent unit to this unit.</summary>
    public double FromSi(double si) => (si - ToSiOffset) / ToSiFactor;

    public static Unit operator *(Unit a, Unit b)
    {
        EnsureNoOffset(a); EnsureNoOffset(b);
        return new($"{a.Symbol}*{b.Symbol}", a.ToSiFactor * b.ToSiFactor, a.Dimension * b.Dimension);
    }

    public static Unit operator /(Unit a, Unit b)
    {
        EnsureNoOffset(a); EnsureNoOffset(b);
        return new($"{a.Symbol}/{b.Symbol}", a.ToSiFactor / b.ToSiFactor, a.Dimension / b.Dimension);
    }

    public Unit Pow(int p)
    {
        if (p == 1) return this;
        EnsureNoOffset(this);
        return new($"{Symbol}^{p}", Math.Pow(ToSiFactor, p), Dimension.Pow(p));
    }

    private static void EnsureNoOffset(Unit u)
    {
        if (u.ToSiOffset != 0)
            throw new UnitException($"Unit '{u.Symbol}' has an offset (e.g. °C) and cannot be combined; use K or the temperature difference unit 'delta_degC'.");
    }

    /// <summary>Parses a unit expression. Throws <see cref="UnitException"/> for unknown symbols.</summary>
    public static Unit Parse(string expression)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expression);
        return ParseCache.GetOrAdd(expression.Trim(), static e => new UnitParser(e).Parse());
    }

    public static bool TryParse(string expression, out Unit? unit)
    {
        try { unit = Parse(expression); return true; }
        catch (UnitException) { unit = null; return false; }
    }

    public override string ToString() => Symbol;

    /// <summary>Lookup of atomic symbols (no prefixes are inferred; every accepted symbol is listed explicitly).</summary>
    internal static readonly FrozenDictionary<string, Unit> Atomic = BuildAtomic();

    public static IReadOnlyCollection<string> KnownSymbols => Atomic.Keys;

    private static FrozenDictionary<string, Unit> BuildAtomic()
    {
        const double g = 9.80665; // standard gravity, m/s²
        var d = new Dictionary<string, Unit>(StringComparer.Ordinal);
        void Add(Dimension dim, double factor, params string[] symbols)
        {
            foreach (var s in symbols) d[s] = new Unit(s, factor, dim);
        }

        // Dimensionless
        Add(Dimension.None, 1, "1", "-", "unitless");
        Add(Dimension.None, 0.01, "%");
        Add(Dimension.None, Math.PI / 180, "deg", "°");
        Add(Dimension.None, 1, "rad");

        // Length
        Add(Dimension.Length, 1, "m");
        Add(Dimension.Length, 1e-3, "mm");
        Add(Dimension.Length, 1e-2, "cm");
        Add(Dimension.Length, 1e-1, "dm");
        Add(Dimension.Length, 1e3, "km");
        Add(Dimension.Length, 1e-6, "um", "µm");
        Add(Dimension.Length, 0.0254, "in", "inch");
        Add(Dimension.Length, 0.3048, "ft");
        Add(Dimension.Length, 0.9144, "yd");
        Add(Dimension.Length, 1609.344, "mi");
        Add(Dimension.Length, 1852, "nmi");

        // Area
        Add(Dimension.Area, 1e4, "ha");
        Add(Dimension.Area, 4046.8564224, "acre");

        // Volume
        Add(Dimension.Volume, 1e-3, "L", "l");
        Add(Dimension.Volume, 1e-6, "mL", "ml");
        Add(Dimension.Volume, 3.785411784e-3, "gal");

        // Mass
        Add(Dimension.Mass, 1, "kg");
        Add(Dimension.Mass, 1e-3, "g");
        Add(Dimension.Mass, 1e3, "t", "tonne", "ton");
        Add(Dimension.Mass, 0.45359237, "lb", "lbm");
        Add(Dimension.Mass, 14.59390294, "slug");

        // Time
        Add(Dimension.Time, 1, "s", "sec");
        Add(Dimension.Time, 60, "min");
        Add(Dimension.Time, 3600, "h", "hr");
        Add(Dimension.Time, 86400, "day", "d");
        Add(Dimension.Time, 365.25 * 86400, "yr", "year");

        // Force (MKS gravitational units are common in Indonesian practice)
        Add(Dimension.Force, 1, "N");
        Add(Dimension.Force, 1e3, "kN");
        Add(Dimension.Force, 1e6, "MN");
        Add(Dimension.Force, g, "kgf", "kg_f");
        Add(Dimension.Force, g * 1e3, "tf", "tonf");
        Add(Dimension.Force, 4.4482216152605, "lbf");
        Add(Dimension.Force, 4448.2216152605, "kip");

        // Pressure / stress
        Add(Dimension.Pressure, 1, "Pa");
        Add(Dimension.Pressure, 1e3, "kPa");
        Add(Dimension.Pressure, 1e6, "MPa");
        Add(Dimension.Pressure, 1e9, "GPa");
        Add(Dimension.Pressure, 1e5, "bar");
        Add(Dimension.Pressure, 101325, "atm");
        Add(Dimension.Pressure, 6894.757293168, "psi");
        Add(Dimension.Pressure, 6894757.293168, "ksi");

        // Energy / power
        Add(Dimension.Energy, 1, "J");
        Add(Dimension.Energy, 1e3, "kJ");
        Add(Dimension.Energy, 3.6e6, "kWh");
        Add(Dimension.Power, 1, "W");
        Add(Dimension.Power, 1e3, "kW");
        Add(Dimension.Power, 1e6, "MW");

        // Velocity, flow
        Add(Dimension.Velocity, 1 / 3.6, "kph");
        Add(Dimension.Velocity, 0.44704, "mph");
        Add(Dimension.Velocity, 1852.0 / 3600, "knot", "kn");
        Add(Dimension.FlowRate, 1e-3, "lps");
        Add(Dimension.FlowRate, 1, "cms");

        // Temperature (offset units are standalone only)
        d["K"] = new Unit("K", 1, Dimension.Temperature);
        d["degC"] = new Unit("degC", 1, Dimension.Temperature, 273.15);
        d["°C"] = new Unit("°C", 1, Dimension.Temperature, 273.15);
        d["degF"] = new Unit("degF", 5.0 / 9.0, Dimension.Temperature, 273.15 - 32 * 5.0 / 9.0);
        d["°F"] = new Unit("°F", 5.0 / 9.0, Dimension.Temperature, 273.15 - 32 * 5.0 / 9.0);
        Add(Dimension.Temperature, 1, "delta_degC");
        Add(Dimension.Temperature, 5.0 / 9.0, "delta_degF");

        return d.ToFrozenDictionary(StringComparer.Ordinal);
    }

    /// <summary>Recursive-descent parser: expr := term (('*'|'/'|'·') term)* ; term := symbol [('^' int) | int-suffix] | '(' expr ')'.</summary>
    private ref struct UnitParser(string text)
    {
        private readonly string _text = text;
        private int _pos;

        public Unit Parse()
        {
            if (Atomic.TryGetValue(_text, out var direct)) return direct;
            var result = ParseExpression();
            SkipSpaces();
            if (_pos != _text.Length) throw new UnitException($"Unexpected '{_text[_pos]}' in unit '{_text}'.");
            return result with { Symbol = _text };
        }

        private Unit ParseExpression()
        {
            Unit left = ParseTerm();
            while (true)
            {
                SkipSpaces();
                if (_pos >= _text.Length) return left;
                char c = _text[_pos];
                if (c is '*' or '·' or '.') { _pos++; left *= ParseTerm(); }
                else if (c == '/') { _pos++; left /= ParseTerm(); }
                else return left;
            }
        }

        private Unit ParseTerm()
        {
            SkipSpaces();
            if (_pos < _text.Length && _text[_pos] == '(')
            {
                _pos++;
                var inner = ParseExpression();
                SkipSpaces();
                if (_pos >= _text.Length || _text[_pos] != ')') throw new UnitException($"Missing ')' in unit '{_text}'.");
                _pos++;
                return ApplyExponent(inner);
            }

            int start = _pos;
            while (_pos < _text.Length && IsSymbolChar(_text[_pos])) _pos++;
            if (start == _pos) throw new UnitException($"Expected a unit symbol at position {start} in '{_text}'.");
            string symbol = _text[start.._pos];

            // Trailing digits as exponent shorthand: m2, m3, cm2. Only if the symbol without digits is known.
            int digitStart = symbol.Length;
            while (digitStart > 0 && char.IsAsciiDigit(symbol[digitStart - 1])) digitStart--;
            if (!Atomic.ContainsKey(symbol) && digitStart > 0 && digitStart < symbol.Length)
            {
                string baseSym = symbol[..digitStart];
                int exp = int.Parse(symbol.AsSpan(digitStart), CultureInfo.InvariantCulture);
                return Lookup(baseSym).Pow(exp);
            }

            return ApplyExponent(Lookup(symbol));
        }

        private Unit ApplyExponent(Unit unit)
        {
            SkipSpaces();
            if (_pos < _text.Length && _text[_pos] == '^')
            {
                _pos++;
                int start = _pos;
                if (_pos < _text.Length && _text[_pos] == '-') _pos++;
                while (_pos < _text.Length && char.IsAsciiDigit(_text[_pos])) _pos++;
                if (!int.TryParse(_text.AsSpan(start, _pos - start), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int exp))
                    throw new UnitException($"Invalid exponent in unit '{_text}'.");
                return unit.Pow(exp);
            }
            if (_pos < _text.Length && _text[_pos] is '²') { _pos++; return unit.Pow(2); }
            if (_pos < _text.Length && _text[_pos] is '³') { _pos++; return unit.Pow(3); }
            return unit;
        }

        private static Unit Lookup(string symbol) =>
            Atomic.TryGetValue(symbol, out var u) ? u : throw new UnitException($"Unknown unit symbol '{symbol}'.");

        private static bool IsSymbolChar(char c) => char.IsLetterOrDigit(c) || c is '_' or '°' or 'µ' or '%';

        private void SkipSpaces()
        {
            while (_pos < _text.Length && _text[_pos] == ' ') _pos++;
        }
    }
}

public sealed class UnitException(string message) : Exception(message);
