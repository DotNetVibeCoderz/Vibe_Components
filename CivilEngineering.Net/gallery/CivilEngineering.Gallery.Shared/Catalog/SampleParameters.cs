using System.Globalization;

namespace CivilEngineering.Gallery.Shared;

/// <summary>An input of a sample.</summary>
/// <param name="Name">Key used by <see cref="SampleArguments"/>.</param>
/// <param name="Label">Label shown to the user.</param>
public abstract record SampleParameter(string Name, LocalizedText Label)
{
    /// <summary>Default value as text.</summary>
    public abstract string DefaultText { get; }

    /// <summary>Turns user text into a valid value, or returns false with the reason.</summary>
    public abstract bool TryNormalize(string? text, out string value, out LocalizedText? error);
}

/// <summary>Numeric input (slider or number box).</summary>
public sealed record NumberParameter(string Name, LocalizedText Label, double Default, double Min, double Max, double Step = 1, LocalizedText? Unit = null)
    : SampleParameter(Name, Label)
{
    public override string DefaultText => Default.ToString("R", CultureInfo.InvariantCulture);

    public override bool TryNormalize(string? text, out string value, out LocalizedText? error)
    {
        value = DefaultText;
        error = null;
        if (!double.TryParse((text ?? "").Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) || !double.IsFinite(v))
        {
            error = new LocalizedText("Enter a number.", "Isi dengan angka.");
            return false;
        }
        if (v < Min || v > Max)
        {
            string range = string.Create(CultureInfo.InvariantCulture, $"{Min:0.####}–{Max:0.####}");
            error = new LocalizedText($"Enter a value in the range {range} {Unit?.En}".TrimEnd() + ".", $"Isi nilai dalam rentang {range} {Unit?.Id}".TrimEnd() + ".");
            return false;
        }
        value = v.ToString("R", CultureInfo.InvariantCulture);
        return true;
    }
}

/// <summary>One option of a <see cref="ChoiceParameter"/>.</summary>
public sealed record ChoiceOption(string Value, LocalizedText Label);

/// <summary>Choice from a fixed list.</summary>
public sealed record ChoiceParameter(string Name, LocalizedText Label, string Default, IReadOnlyList<ChoiceOption> Options)
    : SampleParameter(Name, Label)
{
    /// <summary>Choice whose option values double as labels.</summary>
    public static ChoiceParameter Of(string name, LocalizedText label, string @default, params string[] options) =>
        new(name, label, @default, options.Select(o => new ChoiceOption(o, o)).ToArray());

    public override string DefaultText => Default;

    public override bool TryNormalize(string? text, out string value, out LocalizedText? error)
    {
        bool ok = Options.Any(o => o.Value == text);
        value = ok ? text! : Default;
        error = ok ? null : new LocalizedText("Choose one of the options.", "Pilih salah satu opsi.");
        return ok;
    }
}

/// <summary>Free text with suggestions.</summary>
public sealed record TextParameter(string Name, LocalizedText Label, string Default, IReadOnlyList<string> Suggestions)
    : SampleParameter(Name, Label)
{
    public override string DefaultText => Default;

    public override bool TryNormalize(string? text, out string value, out LocalizedText? error)
    {
        value = (text ?? "").Trim();
        error = null;
        if (value.Length is > 0 and <= 500) return true;
        error = new LocalizedText("Enter between 1 and 500 characters.", "Isi 1 sampai 500 karakter.");
        return false;
    }
}

/// <summary>Validated values of a sample's parameters.</summary>
public sealed class SampleArguments
{
    private readonly Dictionary<string, string> _values;

    private SampleArguments(Dictionary<string, string> values) => _values = values;

    /// <summary>All values as text.</summary>
    public IReadOnlyDictionary<string, string> Values => _values;

    /// <summary>The default values of <paramref name="sample"/>.</summary>
    public static SampleArguments Defaults(Sample sample) => new(sample.Parameters.ToDictionary(p => p.Name, p => p.DefaultText));

    /// <summary>Validates user input. Missing parameters take their defaults; invalid ones are reported by name.</summary>
    public static bool TryCreate(Sample sample, IReadOnlyDictionary<string, string> input, out SampleArguments arguments,
        out IReadOnlyDictionary<string, LocalizedText> errors)
    {
        var values = new Dictionary<string, string>();
        var bad = new Dictionary<string, LocalizedText>();
        foreach (var p in sample.Parameters)
        {
            if (!input.TryGetValue(p.Name, out var text)) { values[p.Name] = p.DefaultText; continue; }
            if (!p.TryNormalize(text, out var v, out var error)) bad[p.Name] = error!;
            values[p.Name] = v;
        }
        arguments = new SampleArguments(values);
        errors = bad;
        return bad.Count == 0;
    }

    /// <summary>Value of a <see cref="NumberParameter"/>.</summary>
    public double Number(string name) => double.Parse(Text(name), CultureInfo.InvariantCulture);

    /// <summary>Value of a <see cref="NumberParameter"/> rounded to an integer.</summary>
    public int Integer(string name) => (int)Math.Round(Number(name));

    /// <summary>Value of a <see cref="ChoiceParameter"/> or <see cref="TextParameter"/>.</summary>
    public string Text(string name) =>
        _values.TryGetValue(name, out var v) ? v : throw new KeyNotFoundException($"The sample has no parameter '{name}'.");

    /// <summary>Value of a <see cref="ChoiceParameter"/> as an enum.</summary>
    public T Choice<T>(string name) where T : struct, Enum => Enum.Parse<T>(Text(name));
}
