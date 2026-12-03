using System.Globalization;

namespace CivilEngineering.DigitalTwin.Rules;

/// <summary>
/// A compiled rule expression such as <c>strain_01 &gt; 800 &amp;&amp; temp_01 &lt; 40</c>.
/// <para>Grammar (lowest to highest precedence):
/// <c>||</c>, <c>&amp;&amp;</c>, <c>== !=</c>, <c>&lt; &lt;= &gt; &gt;=</c>, <c>+ -</c>, <c>* / %</c>, unary <c>! -</c>,
/// primary = number | identifier | function(args) | ( expr ). Identifiers are sensor ids
/// (<c>[A-Za-z_][A-Za-z0-9_.]*</c>); <c>true</c>/<c>false</c> are literals. Functions: <c>abs</c>, <c>min</c>,
/// <c>max</c>, <c>sqrt</c>.</para>
/// <para>Booleans are represented as 1/0. A missing variable makes the dependent sub-expression unknown (null)
/// with three-valued logic for <c>&amp;&amp;</c>/<c>||</c> (false &amp;&amp; unknown = false, true || unknown = true).</para>
/// </summary>
public sealed class RuleExpression
{
    private readonly Node _root;

    private RuleExpression(string source, Node root, IReadOnlyCollection<string> variables)
    {
        Source = source;
        _root = root;
        Variables = variables;
    }

    /// <summary>The original expression text.</summary>
    public string Source { get; }

    /// <summary>Distinct variable (sensor id) names referenced by the expression.</summary>
    public IReadOnlyCollection<string> Variables { get; }

    /// <summary>Parses and compiles an expression.</summary>
    /// <exception cref="FormatException">Syntax error (the message gives the character position).</exception>
    public static RuleExpression Parse(string expression)
    {
        ArgumentNullException.ThrowIfNull(expression);
        var vars = new HashSet<string>(StringComparer.Ordinal);
        var parser = new Parser(expression, vars);
        var root = parser.ParseAll();
        return new RuleExpression(expression, root, vars);
    }

    /// <summary>Evaluates the expression; returns null when a referenced variable is unavailable.</summary>
    /// <param name="lookup">Variable resolver (sensor id → latest value, or null).</param>
    public double? Evaluate(Func<string, double?> lookup) => _root.Eval(lookup);

    /// <summary>Evaluates as a condition: true only when known and non-zero.</summary>
    public bool IsTrue(Func<string, double?> lookup) => Evaluate(lookup) is { } v && v != 0 && !double.IsNaN(v);

    /// <inheritdoc />
    public override string ToString() => Source;

    // ------------------------------------------------------------------ AST

    private abstract class Node { public abstract double? Eval(Func<string, double?> lookup); }

    private sealed class Constant(double value) : Node { public override double? Eval(Func<string, double?> l) => value; }

    private sealed class Variable(string name) : Node { public override double? Eval(Func<string, double?> l) => l(name); }

    private sealed class Unary(char op, Node operand) : Node
    {
        public override double? Eval(Func<string, double?> l) => operand.Eval(l) is { } v ? (op == '!' ? (v == 0 ? 1 : 0) : -v) : null;
    }

    private sealed class Binary(string op, Node left, Node right) : Node
    {
        public override double? Eval(Func<string, double?> l)
        {
            switch (op)
            {
                case "&&":
                    {
                        var a = left.Eval(l);
                        if (a == 0) return 0;
                        var b = right.Eval(l);
                        if (b == 0) return 0;
                        return a is null || b is null ? null : 1;
                    }
                case "||":
                    {
                        var a = left.Eval(l);
                        if (a is { } av && av != 0) return 1;
                        var b = right.Eval(l);
                        if (b is { } bv && bv != 0) return 1;
                        return a is null || b is null ? null : 0;
                    }
            }
            if (left.Eval(l) is not { } x || right.Eval(l) is not { } y) return null;
            return op switch
            {
                "+" => x + y,
                "-" => x - y,
                "*" => x * y,
                "/" => x / y,
                "%" => x % y,
                "<" => x < y ? 1 : 0,
                "<=" => x <= y ? 1 : 0,
                ">" => x > y ? 1 : 0,
                ">=" => x >= y ? 1 : 0,
                "==" => x == y ? 1 : 0,
                "!=" => x != y ? 1 : 0,
                _ => throw new InvalidOperationException(op),
            };
        }
    }

    private sealed class Call(string name, Node[] args) : Node
    {
        public override double? Eval(Func<string, double?> l)
        {
            Span<double> v = stackalloc double[args.Length];
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i].Eval(l) is not { } a) return null;
                v[i] = a;
            }
            switch (name)
            {
                case "abs": return Math.Abs(v[0]);
                case "sqrt": return Math.Sqrt(v[0]);
                case "min": { double m = v[0]; for (int i = 1; i < v.Length; i++) m = Math.Min(m, v[i]); return m; }
                case "max": { double m = v[0]; for (int i = 1; i < v.Length; i++) m = Math.Max(m, v[i]); return m; }
                default: throw new InvalidOperationException(name);
            }
        }
    }

    // ------------------------------------------------------------------ recursive-descent parser

    private ref struct Parser(string text, HashSet<string> vars)
    {
        private int _pos;

        public Node ParseAll()
        {
            var node = ParseOr();
            SkipWs();
            if (_pos < text.Length) throw Error($"Unexpected '{text[_pos]}'");
            return node;
        }

        private Node ParseOr()
        {
            var left = ParseAnd();
            while (Match("||")) left = new Binary("||", left, ParseAnd());
            return left;
        }

        private Node ParseAnd()
        {
            var left = ParseEquality();
            while (Match("&&")) left = new Binary("&&", left, ParseEquality());
            return left;
        }

        private Node ParseEquality()
        {
            var left = ParseRelational();
            while (true)
            {
                if (Match("==")) left = new Binary("==", left, ParseRelational());
                else if (Match("!=")) left = new Binary("!=", left, ParseRelational());
                else return left;
            }
        }

        private Node ParseRelational()
        {
            var left = ParseAdditive();
            while (true)
            {
                if (Match("<=")) left = new Binary("<=", left, ParseAdditive());
                else if (Match(">=")) left = new Binary(">=", left, ParseAdditive());
                else if (Match("<")) left = new Binary("<", left, ParseAdditive());
                else if (Match(">")) left = new Binary(">", left, ParseAdditive());
                else return left;
            }
        }

        private Node ParseAdditive()
        {
            var left = ParseMultiplicative();
            while (true)
            {
                if (Match("+")) left = new Binary("+", left, ParseMultiplicative());
                else if (Match("-")) left = new Binary("-", left, ParseMultiplicative());
                else return left;
            }
        }

        private Node ParseMultiplicative()
        {
            var left = ParseUnary();
            while (true)
            {
                if (Match("*")) left = new Binary("*", left, ParseUnary());
                else if (Match("/")) left = new Binary("/", left, ParseUnary());
                else if (Match("%")) left = new Binary("%", left, ParseUnary());
                else return left;
            }
        }

        private Node ParseUnary()
        {
            SkipWs();
            if (_pos < text.Length && text[_pos] == '!' && !(_pos + 1 < text.Length && text[_pos + 1] == '=')) { _pos++; return new Unary('!', ParseUnary()); }
            if (Match("-")) return new Unary('-', ParseUnary());
            if (Match("+")) return ParseUnary();
            return ParsePrimary();
        }

        private Node ParsePrimary()
        {
            SkipWs();
            if (_pos >= text.Length) throw Error("Unexpected end of expression");
            char c = text[_pos];
            if (c == '(')
            {
                _pos++;
                var inner = ParseOr();
                if (!Match(")")) throw Error("Expected ')'");
                return inner;
            }
            if (char.IsAsciiDigit(c) || c == '.')
            {
                int start = _pos;
                while (_pos < text.Length && (char.IsAsciiDigit(text[_pos]) || text[_pos] == '.')) _pos++;
                if (_pos < text.Length && (text[_pos] == 'e' || text[_pos] == 'E'))
                {
                    _pos++;
                    if (_pos < text.Length && (text[_pos] == '+' || text[_pos] == '-')) _pos++;
                    while (_pos < text.Length && char.IsAsciiDigit(text[_pos])) _pos++;
                }
                var s = text.AsSpan(start, _pos - start);
                if (!double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) throw Error($"Invalid number '{s}'");
                return new Constant(v);
            }
            if (char.IsAsciiLetter(c) || c == '_')
            {
                int start = _pos;
                while (_pos < text.Length && (char.IsAsciiLetterOrDigit(text[_pos]) || text[_pos] is '_' or '.')) _pos++;
                var name = text[start.._pos];
                if (name == "true") return new Constant(1);
                if (name == "false") return new Constant(0);
                SkipWs();
                if (_pos < text.Length && text[_pos] == '(')
                {
                    _pos++;
                    var args = new List<Node>();
                    if (!Match(")"))
                    {
                        do args.Add(ParseOr()); while (Match(","));
                        if (!Match(")")) throw Error("Expected ')' after arguments");
                    }
                    int arity = args.Count;
                    bool ok = name switch
                    {
                        "abs" or "sqrt" => arity == 1,
                        "min" or "max" => arity >= 1,
                        _ => throw Error($"Unknown function '{name}'"),
                    };
                    if (!ok) throw Error($"Wrong number of arguments for '{name}'");
                    return new Call(name, [.. args]);
                }
                vars.Add(name);
                return new Variable(name);
            }
            throw Error($"Unexpected '{c}'");
        }

        private bool Match(string token)
        {
            SkipWs();
            if (string.CompareOrdinal(text, _pos, token, 0, token.Length) != 0) return false;
            // Do not let "<" match the start of "<=", etc. (callers test longer tokens first) and keep "|"/"&" whole.
            _pos += token.Length;
            return true;
        }

        private void SkipWs()
        {
            while (_pos < text.Length && char.IsWhiteSpace(text[_pos])) _pos++;
        }

        private readonly FormatException Error(string message) => new($"{message} at position {_pos} in '{text}'.");
    }
}
