using System.Globalization;
using System.Text;

namespace CivilEngineering.BIM.Step;

/// <summary>
/// Builds an ISO 10303-21:2016 exchange structure: HEADER (FILE_DESCRIPTION, FILE_NAME, FILE_SCHEMA)
/// and a DATA section of <c>#id=TYPE(args);</c> instances with sequential ids.
/// </summary>
public sealed class StepWriter
{
    private readonly StringBuilder _data = new();
    private int _nextId = 1;

    /// <param name="schema">Schema identifier for FILE_SCHEMA, e.g. "IFC4".</param>
    public StepWriter(string schema)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        Schema = schema;
    }

    public string Schema { get; }

    /// <summary>FILE_DESCRIPTION.description entries.</summary>
    public List<string> Description { get; } = ["ViewDefinition [ReferenceView]"];

    /// <summary>FILE_NAME.name.</summary>
    public string FileName { get; set; } = "model.ifc";

    public string Author { get; set; } = "";
    public string Organization { get; set; } = "";

    /// <summary>FILE_NAME.time_stamp; current UTC time when null.</summary>
    public DateTimeOffset? TimeStamp { get; set; }

    /// <summary>Number of instances written so far.</summary>
    public int Count => _nextId - 1;

    /// <summary>Id the next <see cref="Add"/> will return.</summary>
    public int NextId => _nextId;

    /// <summary>Appends an instance and returns its id.</summary>
    /// <param name="type">Entity type name (written upper-case).</param>
    /// <param name="arguments">Attribute values in schema order.</param>
    public int Add(string type, params StepValue[] arguments)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(type);
        int id = _nextId++;
        _data.Append('#').Append(id.ToString(CultureInfo.InvariantCulture)).Append('=').Append(type.ToUpperInvariant()).Append('(');
        for (int i = 0; i < arguments.Length; i++)
        {
            if (i > 0) _data.Append(',');
            arguments[i].WriteTo(_data);
        }
        _data.Append(");\n");
        return id;
    }

    /// <summary>Returns the complete exchange structure text.</summary>
    public string ToText()
    {
        var sb = new StringBuilder(_data.Length + 512);
        sb.Append("ISO-10303-21;\nHEADER;\n");
        sb.Append("FILE_DESCRIPTION(");
        StepValue.List(Description.Select(d => (StepValue)d)).WriteTo(sb);
        sb.Append(",'2;1');\n");
        var ts = (TimeStamp ?? DateTimeOffset.UtcNow).ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);
        sb.Append("FILE_NAME(");
        StepValue.AppendString(sb, FileName);
        sb.Append(',');
        StepValue.AppendString(sb, ts);
        sb.Append(",(");
        StepValue.AppendString(sb, Author);
        sb.Append("),(");
        StepValue.AppendString(sb, Organization);
        sb.Append("),");
        StepValue.AppendString(sb, Core.FrameworkInfo.Generator);
        sb.Append(',');
        StepValue.AppendString(sb, Core.FrameworkInfo.Generator);
        sb.Append(",'');\n");
        sb.Append("FILE_SCHEMA(('").Append(Schema).Append("'));\nENDSEC;\nDATA;\n");
        sb.Append(_data);
        sb.Append("ENDSEC;\nEND-ISO-10303-21;\n");
        return sb.ToString();
    }

    /// <summary>Writes the exchange structure to a file (ASCII-safe; non-ASCII is escaped).</summary>
    public void Save(string path) => File.WriteAllText(path, ToText(), Encoding.ASCII);
}
