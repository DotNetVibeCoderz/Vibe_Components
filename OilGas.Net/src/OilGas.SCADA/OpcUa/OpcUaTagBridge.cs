using System.Collections.Concurrent;
using OilGas.Core.Data;

namespace OilGas.SCADA.OpcUa;

/// <summary>
/// Exposes a <see cref="TagDatabase"/> as OPC UA variables in an <see cref="OpcUaAddressSpace"/>: a <c>Tags</c> folder
/// under Objects, one object per tag prefix (<c>WELL-01.WHP</c> → object <c>WELL-01</c>, variable <c>WHP</c>), NodeIds
/// <c>ns=&lt;ns&gt;;s=&lt;tag name&gt;</c>, Double values with the tag quality mapped to a StatusCode and the unit as description.
/// Values follow <see cref="TagDatabase.ValueChanged"/>; client writes to writable tags go to the <c>writeHandler</c>
/// (e.g. <c>scanner.WriteAsync</c>) or, without one, straight into the tag database.
/// </summary>
public sealed class OpcUaTagBridge : IDisposable
{
    /// <summary>Namespace URI registered for tag variables.</summary>
    public const string NamespaceUri = "urn:OilGas.Net:Tags";

    private readonly TagDatabase _tags;
    private readonly Func<string, double, ValueTask>? _writeHandler;
    private readonly ConcurrentDictionary<string, UaVariableNode> _vars = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, NodeId> _objects = new(StringComparer.OrdinalIgnoreCase);

    public OpcUaTagBridge(OpcUaAddressSpace addressSpace, TagDatabase tags, Func<string, double, ValueTask>? writeHandler = null)
    {
        AddressSpace = addressSpace;
        _tags = tags;
        _writeHandler = writeHandler;
        NamespaceIndex = addressSpace.RegisterNamespace(NamespaceUri);
        RootFolder = new NodeId(NamespaceIndex, NodeIdType.String, "Tags");
        if (!addressSpace.Contains(RootFolder)) addressSpace.AddFolder(RootFolder, "Tags", null, NamespaceIndex);
        foreach (var t in tags.All) AddTag(t);
        tags.ValueChanged += OnValueChanged;
    }

    public OpcUaAddressSpace AddressSpace { get; }
    public ushort NamespaceIndex { get; }
    /// <summary>The <c>Tags</c> folder (ns=&lt;ns&gt;;s=Tags).</summary>
    public NodeId RootFolder { get; }
    public int VariableCount => _vars.Count;

    /// <summary>NodeId of a tag variable.</summary>
    public NodeId NodeIdFor(string tagName) => new(NamespaceIndex, NodeIdType.String, tagName);

    /// <summary>Add a tag that was added to the database after the bridge was created.</summary>
    public UaVariableNode AddTag(Tag tag)
    {
        if (_vars.TryGetValue(tag.Name, out var existing)) return existing;
        int dot = tag.Name.IndexOf('.');
        NodeId parent = RootFolder;
        string leaf = tag.Name;
        if (dot > 0 && dot < tag.Name.Length - 1)
        {
            string prefix = tag.Name[..dot];
            leaf = tag.Name[(dot + 1)..];
            parent = _objects.GetOrAdd(prefix, p =>
            {
                var id = new NodeId(NamespaceIndex, NodeIdType.String, "Tags/" + p);
                if (!AddressSpace.Contains(id)) AddressSpace.AddObject(id, p, RootFolder);
                return id;
            });
        }
        var cur = tag.Current;
        var v = AddressSpace.AddVariable(NodeIdFor(tag.Name), leaf, cur.Value, parent, tag.Writable, string.IsNullOrEmpty(tag.Unit) ? null : tag.Unit);
        v.DataType = NodeId.Numeric(0, (uint)UaBuiltInType.Double);
        v.MinimumSamplingInterval = tag.ScanRate.TotalMilliseconds;
        if (!string.IsNullOrEmpty(tag.Description)) v.Description = new LocalizedText(tag.Description);
        v.SetValue(cur.Value, StatusCode.FromQuality(cur.Quality), cur.Timestamp == default ? null : cur.Timestamp);
        if (tag.Writable) v.WriteHandler = (_, value) => OnClientWrite(tag.Name, value);
        _vars[tag.Name] = v;
        return v;
    }

    /// <summary>Copy every tag's current value into the address space (e.g. after a scan with deadbands).</summary>
    public void Refresh()
    {
        foreach (var t in _tags.All)
        {
            if (!_vars.TryGetValue(t.Name, out var v)) v = AddTag(t);
            var cur = t.Current;
            v.SetValue(cur.Value, StatusCode.FromQuality(cur.Quality), cur.Timestamp == default ? null : cur.Timestamp);
        }
    }

    private void OnValueChanged(Tag tag, TagValue value)
    {
        if (!_vars.TryGetValue(tag.Name, out var v)) v = AddTag(tag);
        v.SetValue(value.Value, StatusCode.FromQuality(value.Quality), value.Timestamp == default ? null : value.Timestamp);
    }

    private StatusCode OnClientWrite(string tagName, object? value)
    {
        if (value is not double d) return StatusCode.BadTypeMismatch;
        try
        {
            if (_writeHandler is not null) _writeHandler(tagName, d).AsTask().GetAwaiter().GetResult();
            else _tags.UpdateValue(tagName, d, DateTime.UtcNow, Quality.Good);
            return StatusCode.Good;
        }
        catch (Exception) { return StatusCode.BadCommunicationError; }
    }

    public void Dispose() => _tags.ValueChanged -= OnValueChanged;
}
