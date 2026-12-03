using System.Buffers.Binary;
using System.IO.Compression;
using CivilEngineering.Visualization.Colors;

namespace CivilEngineering.Visualization.Raster;

/// <summary>
/// RGBA8 raster image (row 0 at the top, straight alpha) with PNG encoding and decoding. Used for
/// hillshades, heat maps, colour-mapped grids and chart backgrounds.
/// </summary>
public sealed class RasterImage
{
    private readonly byte[] _pixels;

    /// <summary>Creates a transparent image.</summary>
    /// <param name="width">Width in pixels (≥ 1).</param>
    /// <param name="height">Height in pixels (≥ 1).</param>
    public RasterImage(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        if ((long)width * height * 4 > Array.MaxLength) throw new ArgumentException("Image is too large.");
        Width = width;
        Height = height;
        _pixels = new byte[width * height * 4];
    }

    private RasterImage(int width, int height, byte[] pixels)
    {
        Width = width;
        Height = height;
        _pixels = pixels;
    }

    public int Width { get; }
    public int Height { get; }

    /// <summary>Raw pixel bytes, RGBA interleaved, row-major from the top-left.</summary>
    public Span<byte> Pixels => _pixels;

    public Rgba this[int x, int y]
    {
        get
        {
            int o = Offset(x, y);
            return new Rgba(_pixels[o], _pixels[o + 1], _pixels[o + 2], _pixels[o + 3]);
        }
        set
        {
            int o = Offset(x, y);
            _pixels[o] = value.R; _pixels[o + 1] = value.G; _pixels[o + 2] = value.B; _pixels[o + 3] = value.A;
        }
    }

    /// <summary>Fills the whole image with one colour.</summary>
    public void Fill(Rgba color)
    {
        for (int o = 0; o < _pixels.Length; o += 4)
        {
            _pixels[o] = color.R; _pixels[o + 1] = color.G; _pixels[o + 2] = color.B; _pixels[o + 3] = color.A;
        }
    }

    private int Offset(int x, int y)
    {
        if ((uint)x >= (uint)Width || (uint)y >= (uint)Height) throw new ArgumentOutOfRangeException(nameof(x), $"Pixel ({x}, {y}) is outside {Width}×{Height}.");
        return (y * Width + x) * 4;
    }

    /// <summary>
    /// Colour-maps a scalar grid. <paramref name="values"/> is row-major with row 0 at the top
    /// (north for north-up rasters). NaN and <paramref name="noData"/> cells become transparent.
    /// </summary>
    /// <param name="values">Grid values (any unit), length = width × height.</param>
    /// <param name="width">Columns.</param>
    /// <param name="height">Rows.</param>
    /// <param name="map">Colour map; <see cref="ColorMap.Viridis"/> when null.</param>
    /// <param name="min">Value mapped to t = 0; the grid minimum when null.</param>
    /// <param name="max">Value mapped to t = 1; the grid maximum when null.</param>
    /// <param name="noData">Optional no-data sentinel.</param>
    public static RasterImage FromGrid(ReadOnlySpan<double> values, int width, int height, ColorMap? map = null, double? min = null, double? max = null, double? noData = null)
    {
        if (values.Length != (long)width * height) throw new ArgumentException($"Expected {width}×{height} = {(long)width * height} values, got {values.Length}.", nameof(values));
        map ??= ColorMap.Viridis;
        var (lo, hi) = Range(values, noData);
        double vmin = min ?? lo, vmax = max ?? hi;
        double scale = vmax > vmin ? 255.0 / (vmax - vmin) : 0;
        var lut = map.ToLookupTable();
        var img = new RasterImage(width, height);
        var px = img._pixels;
        for (int i = 0; i < values.Length; i++)
        {
            double v = values[i];
            int o = i * 4;
            if (double.IsNaN(v) || (noData is { } nd && v == nd)) continue; // stays transparent
            int k = scale == 0 ? 128 : (int)Math.Round(Math.Clamp((v - vmin) * scale, 0, 255));
            var c = lut[k];
            px[o] = c.R; px[o + 1] = c.G; px[o + 2] = c.B; px[o + 3] = c.A;
        }
        return img;
    }

    /// <summary>Single-precision overload of <see cref="FromGrid(ReadOnlySpan{double}, int, int, ColorMap?, double?, double?, double?)"/>.</summary>
    public static RasterImage FromGrid(ReadOnlySpan<float> values, int width, int height, ColorMap? map = null, double? min = null, double? max = null, double? noData = null)
    {
        var d = new double[values.Length];
        for (int i = 0; i < d.Length; i++) d[i] = values[i];
        return FromGrid(d, width, height, map, min, max, noData);
    }

    /// <summary>Colour-maps a 2D array indexed <c>[row, column]</c> with row 0 at the top.</summary>
    public static RasterImage FromGrid(double[,] grid, ColorMap? map = null, double? min = null, double? max = null, double? noData = null)
    {
        int h = grid.GetLength(0), w = grid.GetLength(1);
        var flat = new double[w * h];
        for (int r = 0; r < h; r++)
            for (int c = 0; c < w; c++) flat[r * w + c] = grid[r, c];
        return FromGrid(flat, w, h, map, min, max, noData);
    }

    /// <summary>
    /// Greyscale image from a shade grid in [0, 1] (e.g. a hillshade where 1 is fully lit).
    /// NaN cells are transparent.
    /// </summary>
    public static RasterImage FromShade(ReadOnlySpan<double> shade, int width, int height) =>
        FromGrid(shade, width, height, ColorMap.Grayscale, 0, 1);

    /// <summary>
    /// Multiplies this image's colours by a shade grid in [0, 1], blended by <paramref name="strength"/>
    /// (0 = no change, 1 = full multiply). Produces shaded-relief colour maps.
    /// </summary>
    public RasterImage ApplyShade(ReadOnlySpan<double> shade, double strength = 0.6)
    {
        if (shade.Length != Width * Height) throw new ArgumentException("Shade grid size must match the image.", nameof(shade));
        strength = Math.Clamp(strength, 0, 1);
        var copy = (byte[])_pixels.Clone();
        for (int i = 0; i < shade.Length; i++)
        {
            double s = shade[i];
            if (double.IsNaN(s)) continue;
            double f = 1 - strength + strength * Math.Clamp(s, 0, 1);
            int o = i * 4;
            copy[o] = (byte)Math.Round(copy[o] * f);
            copy[o + 1] = (byte)Math.Round(copy[o + 1] * f);
            copy[o + 2] = (byte)Math.Round(copy[o + 2] * f);
        }
        return new RasterImage(Width, Height, copy);
    }

    /// <summary>Nearest-neighbour upscale by an integer factor (crisp cells for small grids).</summary>
    public RasterImage Upscale(int factor)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(factor, 1);
        var img = new RasterImage(Width * factor, Height * factor);
        for (int y = 0; y < img.Height; y++)
            for (int x = 0; x < img.Width; x++)
            {
                int s = ((y / factor) * Width + x / factor) * 4, d = (y * img.Width + x) * 4;
                img._pixels[d] = _pixels[s]; img._pixels[d + 1] = _pixels[s + 1];
                img._pixels[d + 2] = _pixels[s + 2]; img._pixels[d + 3] = _pixels[s + 3];
            }
        return img;
    }

    private static (double Min, double Max) Range(ReadOnlySpan<double> values, double? noData)
    {
        double lo = double.PositiveInfinity, hi = double.NegativeInfinity;
        foreach (double v in values)
        {
            if (double.IsNaN(v) || double.IsInfinity(v) || (noData is { } nd && v == nd)) continue;
            if (v < lo) lo = v;
            if (v > hi) hi = v;
        }
        return lo <= hi ? (lo, hi) : (0, 1);
    }

    // ---------------------------------------------------------------- PNG (ISO/IEC 15948:2004)

    private static readonly byte[] Signature = [137, 80, 78, 71, 13, 10, 26, 10];
    private static readonly uint[] CrcTable = BuildCrcTable();

    /// <summary>
    /// Encodes as PNG (ISO/IEC 15948): colour type 6 (RGBA), bit depth 8, no interlace. Each scanline
    /// uses the adaptive filter with the smallest sum of absolute differences (§12.8); IDAT is zlib
    /// (RFC 1950) via <see cref="ZLibStream"/>; chunk CRCs are CRC-32 (ISO 3309).
    /// </summary>
    public byte[] ToPng(CompressionLevel level = CompressionLevel.Optimal)
    {
        int stride = Width * 4;
        byte[] idat;
        using (var compressed = new MemoryStream())
        {
            using (var z = new ZLibStream(compressed, level, leaveOpen: true))
            {
                var prev = new byte[stride];
                var candidates = new byte[5][];
                for (int f = 0; f < 5; f++) candidates[f] = new byte[stride + 1];
                for (int y = 0; y < Height; y++)
                {
                    var row = _pixels.AsSpan(y * stride, stride);
                    int best = 0;
                    long bestScore = long.MaxValue;
                    for (int f = 0; f < 5; f++)
                    {
                        var c = candidates[f];
                        c[0] = (byte)f;
                        long score = 0;
                        for (int i = 0; i < stride; i++)
                        {
                            int a = i >= 4 ? row[i - 4] : 0, b = prev[i], cc = i >= 4 ? prev[i - 4] : 0;
                            byte v = f switch
                            {
                                0 => row[i],
                                1 => (byte)(row[i] - a),
                                2 => (byte)(row[i] - b),
                                3 => (byte)(row[i] - ((a + b) >> 1)),
                                _ => (byte)(row[i] - Paeth(a, b, cc)),
                            };
                            c[i + 1] = v;
                            score += v < 128 ? v : 256 - v;
                        }
                        if (score < bestScore) { bestScore = score; best = f; }
                    }
                    z.Write(candidates[best]);
                    row.CopyTo(prev);
                }
            }
            idat = compressed.ToArray();
        }

        using var ms = new MemoryStream(idat.Length + 64);
        ms.Write(Signature);
        Span<byte> ihdr = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr, Width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr[4..], Height);
        ihdr[8] = 8;  // bit depth
        ihdr[9] = 6;  // colour type RGBA
        ihdr[10] = 0; // compression: deflate
        ihdr[11] = 0; // filter method 0
        ihdr[12] = 0; // no interlace
        WriteChunk(ms, "IHDR", ihdr);
        var text = System.Text.Encoding.Latin1.GetBytes("Software\0" + Core.FrameworkInfo.Generator);
        WriteChunk(ms, "tEXt", text);
        WriteChunk(ms, "IDAT", idat);
        WriteChunk(ms, "IEND", []);
        return ms.ToArray();
    }

    /// <summary>Writes the image as a PNG file.</summary>
    public void SavePng(string path) => File.WriteAllBytes(path, ToPng());

    /// <summary>PNG as a <c>data:image/png;base64,…</c> URI for embedding in SVG or HTML.</summary>
    public string ToPngDataUri() => "data:image/png;base64," + Convert.ToBase64String(ToPng());

    /// <summary>
    /// Decodes a non-interlaced 8-bit PNG of colour type 2 (RGB), 6 (RGBA) or 0 (grey). Chunk CRCs are verified.
    /// </summary>
    /// <exception cref="InvalidDataException">Not a PNG, a corrupt chunk, or an unsupported format.</exception>
    public static RasterImage DecodePng(ReadOnlySpan<byte> png)
    {
        if (png.Length < 8 || !png[..8].SequenceEqual(Signature)) throw new InvalidDataException("Not a PNG file (bad signature).");
        int pos = 8, width = 0, height = 0, colorType = -1;
        using var idat = new MemoryStream();
        bool ended = false;
        while (pos + 12 <= png.Length && !ended)
        {
            int len = BinaryPrimitives.ReadInt32BigEndian(png[pos..]);
            if (len < 0 || pos + 12 + len > png.Length) throw new InvalidDataException("PNG chunk exceeds file length.");
            var typeAndData = png.Slice(pos + 4, 4 + len);
            uint crc = BinaryPrimitives.ReadUInt32BigEndian(png[(pos + 8 + len)..]);
            if (Crc32(typeAndData) != crc) throw new InvalidDataException($"PNG chunk CRC mismatch at offset {pos}.");
            string type = System.Text.Encoding.ASCII.GetString(typeAndData[..4]);
            var data = typeAndData[4..];
            switch (type)
            {
                case "IHDR":
                    width = BinaryPrimitives.ReadInt32BigEndian(data);
                    height = BinaryPrimitives.ReadInt32BigEndian(data[4..]);
                    if (data[8] != 8) throw new InvalidDataException($"Unsupported PNG bit depth {data[8]}.");
                    colorType = data[9];
                    if (colorType is not (0 or 2 or 6)) throw new InvalidDataException($"Unsupported PNG colour type {colorType}.");
                    if (data[12] != 0) throw new InvalidDataException("Interlaced PNG is not supported.");
                    break;
                case "IDAT": idat.Write(data); break;
                case "IEND": ended = true; break;
            }
            pos += 12 + len;
        }
        if (width <= 0 || height <= 0) throw new InvalidDataException("PNG has no IHDR.");
        int bpp = colorType switch { 0 => 1, 2 => 3, _ => 4 };
        int stride = width * bpp;
        var raw = new byte[(long)(stride + 1) * height];
        idat.Position = 0;
        using (var z = new ZLibStream(idat, CompressionMode.Decompress))
        {
            int read = 0;
            while (read < raw.Length)
            {
                int n = z.Read(raw, read, raw.Length - read);
                if (n == 0) throw new InvalidDataException("PNG image data is truncated.");
                read += n;
            }
        }
        var img = new RasterImage(width, height);
        var prev = new byte[stride];
        var cur = new byte[stride];
        for (int y = 0; y < height; y++)
        {
            int filter = raw[y * (stride + 1)];
            var src = raw.AsSpan(y * (stride + 1) + 1, stride);
            for (int i = 0; i < stride; i++)
            {
                int a = i >= bpp ? cur[i - bpp] : 0, b = prev[i], c = i >= bpp ? prev[i - bpp] : 0;
                cur[i] = filter switch
                {
                    0 => src[i],
                    1 => (byte)(src[i] + a),
                    2 => (byte)(src[i] + b),
                    3 => (byte)(src[i] + ((a + b) >> 1)),
                    4 => (byte)(src[i] + Paeth(a, b, c)),
                    _ => throw new InvalidDataException($"Invalid PNG filter type {filter}."),
                };
            }
            for (int x = 0; x < width; x++)
            {
                int d = (y * width + x) * 4, s = x * bpp;
                switch (bpp)
                {
                    case 1: img._pixels[d] = img._pixels[d + 1] = img._pixels[d + 2] = cur[s]; img._pixels[d + 3] = 255; break;
                    case 3: img._pixels[d] = cur[s]; img._pixels[d + 1] = cur[s + 1]; img._pixels[d + 2] = cur[s + 2]; img._pixels[d + 3] = 255; break;
                    default: cur.AsSpan(s, 4).CopyTo(img._pixels.AsSpan(d)); break;
                }
            }
            (prev, cur) = (cur, prev);
        }
        return img;
    }

    /// <summary>CRC-32 (ISO 3309 / ITU-T V.42 polynomial 0xEDB88320) as used by PNG chunks.</summary>
    public static uint Crc32(ReadOnlySpan<byte> data)
    {
        uint c = 0xFFFFFFFFu;
        foreach (byte b in data) c = CrcTable[(c ^ b) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFFu;
    }

    private static void WriteChunk(Stream s, string type, ReadOnlySpan<byte> data)
    {
        Span<byte> header = stackalloc byte[8];
        BinaryPrimitives.WriteInt32BigEndian(header, data.Length);
        System.Text.Encoding.ASCII.GetBytes(type, header[4..]);
        s.Write(header);
        s.Write(data);
        uint c = 0xFFFFFFFFu;
        foreach (byte b in header[4..]) c = CrcTable[(c ^ b) & 0xFF] ^ (c >> 8);
        foreach (byte b in data) c = CrcTable[(c ^ b) & 0xFF] ^ (c >> 8);
        Span<byte> crc = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crc, c ^ 0xFFFFFFFFu);
        s.Write(crc);
    }

    private static int Paeth(int a, int b, int c)
    {
        int p = a + b - c;
        int pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }

    private static uint[] BuildCrcTable()
    {
        var t = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            t[n] = c;
        }
        return t;
    }
}
