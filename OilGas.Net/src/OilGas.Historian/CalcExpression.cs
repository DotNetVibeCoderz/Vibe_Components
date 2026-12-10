using System.Globalization;

namespace OilGas.Historian;

/// <summary>
/// Compiled arithmetic expression for calculated tags. Grammar: numbers, tag references, <c>+ - * / ^</c>,
/// unary minus, parentheses and functions <c>abs, min, max, sqrt, pow, exp, ln, log10, round, clamp, avg</c>,
/// constants <c>pi</c>, <c>e</c>. Tag references are bare identifiers (<c>SEP_01.PRES</c>) or quoted /
/// bracketed for names with special characters: <c>'WELL-01.QO'</c> or <c>[WELL-01.QO]</c>.
/// Example: <c>[WELL-01.QO] + [WELL-02.QO] - 0.5 * abs([PIPE-01.QIN] - [PIPE-01.QOUT])</c>.
/// </summary>
public sealed class CalcExpression
{
    private abstract class Node { public abstract double Eval(ReadOnlySpan<double> v); }
    private sealed class Num(double x) : Node { public readonly double X = x; public override double Eval(ReadOnlySpan<double> v) => X; }
    private sealed class Var(int i) : Node { public override double Eval(ReadOnlySpan<double> v) => v[i]; }
    private sealed class Neg(Node a) : Node { public override double Eval(ReadOnlySpan<double> v) => -a.Eval(v); }
    private sealed class Bin(char op, Node a, Node b) : Node
    {
        public override double Eval(ReadOnlySpan<double> v)
        {
            double x = a.Eval(v), y = b.Eval(v);
            return op switch { '+' => x + y, '-' => x - y, '*' => x * y, '/' => x / y, _ => Math.Pow(x, y) };
        }
    }
    private sealed class Fn(string name, Node[] args) : Node
    {
        public override double Eval(ReadOnlySpan<double> v)
        {
            switch (name)
            {
                case "abs": return Math.Abs(args[0].Eval(v));
                case "sqrt": return Math.Sqrt(args[0].Eval(v));
                case "exp": return Math.Exp(args[0].Eval(v));
                case "ln": case "log": return Math.Log(args[0].Eval(v));
                case "log10": return Math.Log10(args[0].Eval(v));
                case "round": return args.Length > 1 ? Math.Round(args[0].Eval(v), (int)args[1].Eval(v)) : Math.Round(args[0].Eval(v));
                case "pow": return Math.Pow(args[0].Eval(v), args[1].Eval(v));
                case "clamp": return Math.Clamp(args[0].Eval(v), args[1].Eval(v), args[2].Eval(v));
                case "min": { double m = args[0].Eval(v); for (int i = 1; i < args.Length; i++) m = Math.Min(m, args[i].Eval(v)); return m; }
                case "max": { double m = args[0].Eval(v); for (int i = 1; i < args.Length; i++) m = Math.Max(m, args[i].Eval(v)); return m; }
                case "avg": { double s = 0; foreach (var a in args) s += a.Eval(v); return s / args.Length; }
                default: throw new InvalidOperationException(name);
            }
        }
    }

    private static readonly Dictionary<string, (int Min, int Max)> Functions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["abs"] = (1, 1), ["sqrt"] = (1, 1), ["exp"] = (1, 1), ["ln"] = (1, 1), ["log"] = (1, 1), ["log10"] = (1, 1),
        ["round"] = (1, 2), ["pow"] = (2, 2), ["clamp"] = (3, 3), ["min"] = (1, 64), ["max"] = (1, 64), ["avg"] = (1, 64),
    };

    private readonly Node _root;
    private readonly List<string> _vars;

    private CalcExpression(string text, Node root, List<string> vars) { Text = text; _root = root; _vars = vars; }

    public string Text { get; }
    /// <summary>Referenced tag names in index order (the order expected by <see cref="Evaluate(ReadOnlySpan{double})"/>).</summary>
    public IReadOnlyList<string> Variables => _vars;

    /// <summary>Evaluate with values supplied in <see cref="Variables"/> order.</summary>
    public double Evaluate(ReadOnlySpan<double> values) => _root.Eval(values);

    /// <summary>Evaluate resolving each variable by name.</summary>
    public double Evaluate(Func<string, double> resolve)
    {
        Span<double> v = _vars.Count <= 32 ? stackalloc double[_vars.Count] : new double[_vars.Count];
        for (int i = 0; i < v.Length; i++) v[i] = resolve(_vars[i]);
        return _root.Eval(v);
    }

    public override string ToString() => Text;

    /// <summary>Parse and compile an expression; throws <see cref="FormatException"/> on syntax errors.</summary>
    public static CalcExpression Parse(string text)
    {
        var p = new Parser(text);
        var root = p.ParseExpr();
        p.SkipWs();
        if (p.Pos < text.Length) throw new FormatException($"Unexpected '{text[p.Pos]}' at {p.Pos}.");
        return new CalcExpression(text, root, p.Vars);
    }

    private sealed class Parser(string s)
    {
        public int Pos;
        public readonly List<string> Vars = [];

        public void SkipWs() { while (Pos < s.Length && char.IsWhiteSpace(s[Pos])) Pos++; }
        private bool Eat(char c) { SkipWs(); if (Pos < s.Length && s[Pos] == c) { Pos++; return true; } return false; }

        public Node ParseExpr()
        {
            var left = ParseTerm();
            while (true)
            {
                if (Eat('+')) left = new Bin('+', left, ParseTerm());
                else if (Eat('-')) left = new Bin('-', left, ParseTerm());
                else return left;
            }
        }

        private Node ParseTerm()
        {
            var left = ParseUnary();
            while (true)
            {
                if (Eat('*')) left = new Bin('*', left, ParseUnary());
                else if (Eat('/')) left = new Bin('/', left, ParseUnary());
                else return left;
            }
        }

        private Node ParseUnary()
        {
            if (Eat('-')) return new Neg(ParseUnary());
            if (Eat('+')) return ParseUnary();
            return ParsePower();
        }

        private Node ParsePower()
        {
            var b = ParsePrimary();
            if (Eat('^')) return new Bin('^', b, ParseUnary()); // right-associative
            return b;
        }

        private Node VarNode(string name)
        {
            int i = Vars.FindIndex(x => string.Equals(x, name, StringComparison.OrdinalIgnoreCase));
            if (i < 0) { i = Vars.Count; Vars.Add(name); }
            return new Var(i);
        }

        private Node ParsePrimary()
        {
            SkipWs();
            if (Pos >= s.Length) throw new FormatException("Unexpected end of expression.");
            char c = s[Pos];
            if (c == '(')
            {
                Pos++;
                var e = ParseExpr();
                if (!Eat(')')) throw new FormatException($"Missing ')' at {Pos}.");
                return e;
            }
            if (c == '\'' || c == '"' || c == '[')
            {
                char close = c == '[' ? ']' : c;
                int end = s.IndexOf(close, Pos + 1);
                if (end < 0) throw new FormatException($"Unterminated tag reference at {Pos}.");
                var name = s[(Pos + 1)..end];
                Pos = end + 1;
                return VarNode(name);
            }
            if (char.IsDigit(c) || c == '.')
            {
                int start = Pos;
                while (Pos < s.Length && (char.IsDigit(s[Pos]) || s[Pos] == '.')) Pos++;
                if (Pos < s.Length && (s[Pos] == 'e' || s[Pos] == 'E'))
                {
                    int save = Pos;
                    Pos++;
                    if (Pos < s.Length && (s[Pos] == '+' || s[Pos] == '-')) Pos++;
                    if (Pos < s.Length && char.IsDigit(s[Pos])) { while (Pos < s.Length && char.IsDigit(s[Pos])) Pos++; }
                    else Pos = save;
                }
                return new Num(double.Parse(s.AsSpan(start, Pos - start), NumberStyles.Float, CultureInfo.InvariantCulture));
            }
            if (char.IsLetter(c) || c == '_')
            {
                int start = Pos;
                while (Pos < s.Length && (char.IsLetterOrDigit(s[Pos]) || s[Pos] is '_' or '.' or ':')) Pos++;
                var id = s[start..Pos];
                if (Eat('('))
                {
                    if (!Functions.TryGetValue(id, out var arity)) throw new FormatException($"Unknown function '{id}'.");
                    var args = new List<Node>();
                    if (!Eat(')'))
                    {
                        do args.Add(ParseExpr()); while (Eat(','));
                        if (!Eat(')')) throw new FormatException($"Missing ')' after arguments of {id}.");
                    }
                    if (args.Count < arity.Min || args.Count > arity.Max) throw new FormatException($"Function '{id}' takes {arity.Min}..{arity.Max} arguments.");
                    return new Fn(id.ToLowerInvariant(), [.. args]);
                }
                if (id.Equals("pi", StringComparison.OrdinalIgnoreCase)) return new Num(Math.PI);
                if (id.Equals("e", StringComparison.OrdinalIgnoreCase)) return new Num(Math.E);
                return VarNode(id);
            }
            throw new FormatException($"Unexpected '{c}' at {Pos}.");
        }
    }
}
