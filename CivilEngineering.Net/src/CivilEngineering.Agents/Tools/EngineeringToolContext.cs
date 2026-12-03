using CivilEngineering.BIM.Geometry;
using CivilEngineering.BIM.Ifc;
using CivilEngineering.BIM.Samples;

namespace CivilEngineering.Agents.Tools;

/// <summary>
/// File access shared by the engineering tools: resolves paths, optionally confines them to one folder,
/// and caches recently opened IFC models. All tools only read files.
/// </summary>
public sealed class EngineeringToolContext
{
    /// <summary>Value of a file argument that selects the built-in sample instead of a file.</summary>
    public const string Sample = "sample";

    private const int CacheSize = 3;
    private readonly Lock _gate = new();
    private readonly List<(string Key, LoadedIfc Model)> _cache = [];

    /// <summary>Folder against which relative paths are resolved (default: the current directory).</summary>
    public string WorkingDirectory { get; init; } = Directory.GetCurrentDirectory();

    /// <summary>When true, tools refuse files outside <see cref="WorkingDirectory"/>. Recommended when a remote model chooses the paths.</summary>
    public bool RestrictToWorkingDirectory { get; init; }

    /// <summary>Resolves a path argument to an existing file.</summary>
    /// <exception cref="ToolInputException">The path is empty, outside the allowed folder, of the wrong type or missing.</exception>
    public string ResolveFile(string path, params string[] extensions)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ToolInputException("The file path is empty.");
        string full;
        string root = Path.GetFullPath(WorkingDirectory);
        try { full = Path.GetFullPath(path.Trim(), root); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new ToolInputException($"'{path}' is not a valid path.");
        }
        if (RestrictToWorkingDirectory && !IsInside(root, full)) throw new ToolInputException($"'{path}' is outside the allowed folder '{root}'.");
        if (extensions.Length > 0 && !extensions.Contains(Path.GetExtension(full), StringComparer.OrdinalIgnoreCase))
            throw new ToolInputException($"'{path}' must be a {string.Join(" or ", extensions)} file.");
        if (!File.Exists(full)) throw new ToolInputException($"File not found: '{full}'.");
        // A link inside the folder must not lead out of it.
        if (RestrictToWorkingDirectory && File.ResolveLinkTarget(full, returnFinalTarget: true) is { } target && !IsInside(root, target.FullName))
            throw new ToolInputException($"'{path}' links outside the allowed folder '{root}'.");
        return full;
    }

    /// <summary>Opens an IFC model ("sample" gives the built-in three-storey office), reusing an unchanged cached copy.</summary>
    public LoadedIfc LoadIfc(string? path)
    {
        bool sample = string.IsNullOrWhiteSpace(path) || path.Trim().Equals(Sample, StringComparison.OrdinalIgnoreCase);
        string key = Sample, source = "built-in sample office";
        if (!sample)
        {
            source = ResolveFile(path!, ".ifc");
            var info = new FileInfo(source);
            key = $"{source}|{info.Length}|{info.LastWriteTimeUtc.Ticks}";
        }
        lock (_gate)
        {
            int hit = _cache.FindIndex(c => c.Key == key);
            if (hit >= 0) return _cache[hit].Model;
            var loaded = new LoadedIfc(source, sample ? SampleModels.SmallOfficeBuilding() : IfcModel.Load(source));
            if (_cache.Count >= CacheSize) _cache.RemoveAt(0);
            _cache.Add((key, loaded));
            return loaded;
        }
    }

    private static bool IsInside(string root, string full)
    {
        string relative = Path.GetRelativePath(root, full);
        return !Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }
}

/// <summary>An open IFC model and its lazily extracted geometry.</summary>
public sealed class LoadedIfc(string source, IfcModel model)
{
    private readonly Lazy<ModelGeometry> _geometry = new(() => IfcGeometryExtractor.ExtractModel(model));

    /// <summary>File path or sample label.</summary>
    public string Source { get; } = source;

    /// <summary>The model.</summary>
    public IfcModel Model { get; } = model;

    /// <summary>Extracted element geometry (computed once).</summary>
    public ModelGeometry Geometry => _geometry.Value;
}
