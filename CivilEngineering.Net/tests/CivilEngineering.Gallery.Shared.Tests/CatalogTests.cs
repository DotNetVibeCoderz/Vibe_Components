namespace CivilEngineering.Gallery.Shared.Tests;

public class CatalogTests
{
    [Fact]
    public void Ids_are_unique_and_url_friendly()
    {
        Assert.True(SampleCatalog.All.Count >= 24);
        Assert.Equal(SampleCatalog.All.Count, SampleCatalog.All.Select(s => s.Id).Distinct().Count());
        Assert.All(SampleCatalog.All, s => Assert.Matches("^[a-z0-9-]+$", s.Id));
    }

    [Fact]
    public void Every_sample_class_is_in_the_catalogue()
    {
        var types = typeof(Sample).Assembly.GetTypes().Where(t => t.IsSubclassOf(typeof(Sample)) && !t.IsAbstract);
        Assert.Empty(types.Except(SampleCatalog.All.Select(s => s.GetType())));
    }

    [Fact]
    public void Every_category_has_data_and_samples()
    {
        Assert.Equal(Enum.GetValues<SampleCategory>().Order(), SampleCatalog.Categories.Select(c => c.Category).Order());
        Assert.All(SampleCatalog.Categories, c => Assert.NotEmpty(SampleCatalog.In(c.Category)));
        Assert.All(SampleCatalog.Categories, c => Assert.Equal(c.Category, SampleCatalog.Find(c.Cover)?.Category));
        Assert.Equal(13, SampleCatalog.Modules.Count);
    }

    [Theory]
    [InlineData("gempa", "sni-1726-spectrum")]
    [InlineData("flood", "flood-inundation")]
    [InlineData("SNI 1729", "portal-frame")]
    public void Search_finds_samples_in_both_languages(string query, string id) =>
        Assert.Contains(SampleCatalog.Search(query), s => s.Id == id);

    [Fact]
    public void Search_without_words_returns_everything_and_nonsense_returns_nothing()
    {
        Assert.Equal(SampleCatalog.All.Count, SampleCatalog.Search(" ").Count());
        Assert.Empty(SampleCatalog.Search("zzzz"));
    }

    [Fact]
    public void Localized_text_splits_on_the_separator()
    {
        LocalizedText two = "Base shear | Gaya geser dasar", one = "SDS";
        Assert.Equal("Base shear", two.Get(GalleryLanguage.English));
        Assert.Equal("Gaya geser dasar", two.Get(GalleryLanguage.Indonesian));
        Assert.False(one.IsBilingual);
        Assert.Equal("SDS", one.Get(GalleryLanguage.Indonesian));
    }

    [Fact]
    public void Invalid_input_is_reported_by_parameter()
    {
        var sample = SampleCatalog.Find("portal-frame")!;
        var input = new Dictionary<string, string> { ["span"] = "500", ["height"] = "abc", ["live"] = "4,5" };
        Assert.False(SampleArguments.TryCreate(sample, input, out var args, out var errors));
        Assert.Equal(["height", "span"], errors.Keys.Order());
        Assert.Equal(24, args.Number("span"));   // falls back to the default
        Assert.Equal(4.5, args.Number("live"));  // a decimal comma is accepted
    }

    [Theory]
    [InlineData(-0.001, 1, "0.0")]
    [InlineData(-1234.5, 1, "−1,234.5")]
    [InlineData(double.NaN, 2, "–")]
    public void Numbers_are_formatted(double value, int decimals, string expected)
    {
        Assert.Equal(expected, Format.Number(value, decimals));
        Assert.True(Format.IsNumeric(Format.Number(value, decimals)));
    }
}
