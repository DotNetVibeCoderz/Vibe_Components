using System.Text.Json;
using CivilEngineering.GIS.Features;
using CivilEngineering.Integrations.GeoPandas;
using GeoPandas.Net;

namespace CivilEngineering.Integrations.Tests;

public class GeoPandasTests
{
    private static FeatureCollection Parcels()
    {
        var fc = new FeatureCollection(32748);
        int i = 0;
        foreach (var g in NetTopologySuiteTests.AllKinds())
        {
            fc.Add(g, new Dictionary<string, object?>
            {
                ["name"] = i == 3 ? null : $"parcel {i}",
                ["area_m2"] = i == 2 ? null : 100.0 * i,
                ["built"] = i % 2 == 0,
                ["mixed"] = i == 1 ? "text" : i,
            }, $"p{i}");
            i++;
        }
        return fc;
    }

    [Fact]
    public void Feature_collection_round_trips_through_a_geodataframe_with_crs_and_attributes()
    {
        var fc = Parcels();
        var gdf = fc.ToGeoDataFrame();

        Assert.Equal(fc.Count, gdf.RowCount);
        Assert.Equal(32748, gdf.Crs!.Epsg);
        Assert.True(gdf.Crs.IsProjected);
        Assert.Equal(["fid", "name", "area_m2", "built", "mixed", "geometry"], gdf.ColumnNames);
        Assert.Equal(typeof(double), gdf["area_m2"].DataType);
        Assert.Equal(typeof(string), gdf["name"].DataType);
        Assert.Equal(typeof(bool), gdf["built"].DataType);
        Assert.True(gdf["area_m2"].IsNull(2));

        var back = gdf.ToFeatureCollection();
        Assert.Equal(32748, back.Epsg);
        Assert.Equal(fc.Select(f => f.Id), back.Select(f => f.Id));
        Assert.Null(back[3]["name"]);
        Assert.Null(back[2]["area_m2"]);
        Assert.Equal("text", back[1]["mixed"]);
        Assert.Equal(4.0, back[4]["mixed"]);
        Assert.Equal(GeoJson.Write(fc), GeoJson.Write(back));
        for (int i = 0; i < fc.Count; i++)
            Assert.Equal(GeoJson.WriteGeometry(fc[i].Geometry!), GeoJson.WriteGeometry(back[i].Geometry!));
    }

    [Fact]
    public void Geopandas_operations_apply_and_results_come_back()
    {
        var fc = new FeatureCollection(32748);
        fc.Add(NetTopologySuiteTests.Square(0, 0, 10), new Dictionary<string, object?> { ["zone"] = "R" });
        fc.Add(NetTopologySuiteTests.Square(10, 0, 10), new Dictionary<string, object?> { ["zone"] = "R" });
        fc.Add(NetTopologySuiteTests.Square(30, 0, 5), new Dictionary<string, object?> { ["zone"] = "C" });

        var gdf = fc.ToGeoDataFrame();
        Assert.Equal([100.0, 100.0, 25.0], gdf.Area().Values.ToArray());
        var dissolved = gdf.Dissolve("zone").ToFeatureCollection();
        Assert.Equal(2, dissolved.Count);
        Assert.Equal(200, dissolved.Single(f => (string?)f["zone"] == "R").Geometry!.Area, 9);

        var buffered = gdf.Buffer(1).ToFeatureCollection();
        Assert.Equal(100 + 40 + Math.PI, buffered[0].Geometry!.Area, 1);
        Assert.Equal(32748, buffered.Epsg);
    }

    [Fact]
    public void Json_and_missing_crs_are_handled()
    {
        var fc = new FeatureCollection();
        var tags = JsonDocument.Parse("""{"a":[1,2]}""").RootElement.Clone();
        fc.Add(new GeoPoint(1, 2), new Dictionary<string, object?> { ["tags"] = tags });
        fc.Add(new Feature(null, new Dictionary<string, object?> { ["tags"] = null }));
        var gdf = fc.ToGeoDataFrame();
        Assert.Null(gdf.Crs);
        Assert.DoesNotContain("fid", gdf.ColumnNames);
        var back = gdf.ToFeatureCollection();
        Assert.Null(back.Epsg);
        Assert.Null(back[1].Geometry);
        Assert.Equal(tags.GetRawText(), ((JsonElement)back[0]["tags"]!).GetRawText());
        Assert.Throws<ArgumentException>(() => new FeatureCollection([new Feature(new GeoPoint(0, 0), new Dictionary<string, object?> { ["fid"] = 1.0 }, "x")]).ToGeoDataFrame());
    }
}
