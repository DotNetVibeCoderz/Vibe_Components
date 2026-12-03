using System.Globalization;
using System.Text;
using System.Text.Json;
using CivilEngineering.Gallery.Shared;

namespace CivilEngineering.Gallery.Web.Services;

/// <summary>
/// Serves the binary parts of results over HTTP: <c>/result/{sample}/{block}/{kind}?{arguments}</c> with kind
/// <c>model.glb</c>, <c>image.png</c>, <c>background.png</c>, <c>animation.json</c> or <c>file</c>.
/// </summary>
public static class ResultFiles
{
    public static string Url(Sample sample, SampleArguments arguments, int block, string kind) =>
        $"result/{sample.Id}/{block}/{kind}{SampleRunner.Query(arguments)}";

    public static void MapResultFiles(this WebApplication app) =>
        app.MapGet("/result/{id}/{block:int}/{kind}", async (string id, int block, string kind, HttpContext http, SampleRunner runner) =>
        {
            if (SampleCatalog.Find(id) is not { } sample) return Results.NotFound();
            var input = http.Request.Query.ToDictionary(q => q.Key, q => q.Value.ToString());
            if (!SampleArguments.TryCreate(sample, input, out var arguments, out _)) return Results.BadRequest();
            var blocks = (await runner.RunAsync(sample, arguments)).Result.Blocks;
            if (block < 0 || block >= blocks.Count) return Results.NotFound();
            http.Response.Headers.CacheControl = "private, max-age=600";
            return (blocks[block], kind) switch
            {
                (Model3DBlock m, "model.glb") => Results.Bytes(m.Glb, "model/gltf-binary"),
                (ImageBlock i, "image.png") => Results.Bytes(i.Png, "image/png"),
                (GeoJsonBlock { BackgroundPng: { } png }, "background.png") => Results.Bytes(png, "image/png"),
                (AnimationBlock a, "animation.json") => Results.Bytes(Encode(a), "application/json"),
                (FileBlock f, "file") => Results.File(f.Content, f.ContentType, f.FileName),
                _ => Results.NotFound(),
            };
        });

    /// <summary>
    /// Compact animation: shapes are arrays [kind, colour index, stroke width, …points] with one decimal, images are data URIs.
    /// </summary>
    private static byte[] Encode(AnimationBlock a)
    {
        var colors = new Dictionary<string, int>();
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteNumber("width", a.Width);
            w.WriteNumber("height", a.Height);
            w.WriteNumber("fps", a.FramesPerSecond);
            if (a.BackgroundPng is not null) w.WriteString("backgroundImage", DataUri(a.BackgroundPng));
            w.WritePropertyName("background");
            Shapes(a.Background);
            w.WriteStartArray("frames");
            foreach (var f in a.Frames)
            {
                w.WriteStartObject();
                w.WriteString("t", a.TimeText(f));
                if (f.Png is not null) w.WriteString("image", DataUri(f.Png));
                w.WritePropertyName("shapes");
                Shapes(f.Shapes);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteStartArray("colors");
            foreach (var c in colors.OrderBy(c => c.Value)) w.WriteStringValue(c.Key);
            w.WriteEndArray();
            w.WriteEndObject();

            void Shapes(IReadOnlyList<FrameShape> shapes)
            {
                w.WriteStartArray();
                foreach (var s in shapes)
                {
                    if (!colors.TryGetValue(s.Color, out int color)) colors[s.Color] = color = colors.Count;
                    w.WriteStartArray();
                    w.WriteNumberValue((int)s.Kind);
                    w.WriteNumberValue(color);
                    w.WriteNumberValue(s.StrokeWidth);
                    foreach (double v in s.Points) w.WriteRawValue(Math.Round(v, 1).ToString("0.#", CultureInfo.InvariantCulture));
                    w.WriteEndArray();
                }
                w.WriteEndArray();
            }
        }
        return stream.ToArray();

        static string DataUri(byte[] png) => "data:image/png;base64," + Convert.ToBase64String(png);
    }

    /// <summary>File size for people.</summary>
    public static string Size(int bytes) => bytes < 1024 ? $"{bytes} B" : $"{Format.Number(bytes / 1024.0, bytes < 10240 ? 1 : 0)} KB";
}
