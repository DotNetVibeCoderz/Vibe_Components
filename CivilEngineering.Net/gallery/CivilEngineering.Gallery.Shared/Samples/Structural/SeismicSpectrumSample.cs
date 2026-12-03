using CivilEngineering.Structural.Seismic;

namespace CivilEngineering.Gallery.Shared.Samples.Structural;

public sealed class SeismicSpectrumSample : Sample
{
    public override string Id => "sni-1726-spectrum";
    public override SampleCategory Category => SampleCategory.Structural;
    public override LocalizedText Title => "Build an SNI 1726 response spectrum | Susun spektrum respons SNI 1726";
    public override LocalizedText Summary =>
        "Go from mapped accelerations and soil class to the design spectrum, seismic design category and storey forces. | " +
        "Dari percepatan peta gempa dan kelas situs ke spektrum desain, kategori desain seismik, dan gaya tiap lantai.";
    public override LocalizedText About => new(
        "Site factors Fa and Fv are interpolated from SNI 1726:2019 Tables 6 and 7. The design spectrum has four branches: rising to T0, constant SDS to Ts, SD1/T to TL and SD1·TL/T² beyond.\n\nStorey forces use the equivalent lateral force procedure (§7.8) for a special concrete moment frame (R = 8, Cd = 5.5) with 3.6 m storeys of 4,000 kN each. Read Ss and S1 for your site from the official hazard map (rsa.ciptakarya.pu.go.id).",
        "Faktor situs Fa dan Fv diinterpolasi dari Tabel 6 dan 7 SNI 1726:2019. Spektrum desain memiliki empat cabang: naik sampai T0, SDS konstan sampai Ts, SD1/T sampai TL, lalu SD1·TL/T².\n\nGaya lantai memakai prosedur gaya lateral ekivalen (§7.8) untuk rangka beton pemikul momen khusus (R = 8, Cd = 5,5) dengan tinggi lantai 3,6 m dan berat 4.000 kN per lantai. Baca Ss dan S1 lokasi Anda dari peta gempa resmi (rsa.ciptakarya.pu.go.id).");
    public override IReadOnlyList<string> Tags => ["SNI 1726", "ELF", "earthquake"];
    public override IReadOnlyList<SampleParameter> Parameters =>
    [
        new NumberParameter("ss", "Ss (0.2 s, MCER)", 0.78, 0.1, 2.5, 0.01, "g"),
        new NumberParameter("s1", "S1 (1 s, MCER)", 0.38, 0.05, 1.2, 0.01, "g"),
        new ChoiceParameter("site", "Site class | Kelas situs", "SD",
        [
            new("SA", "SA, hard rock | SA, batuan keras"), new("SB", "SB, rock | SB, batuan"), new("SC", "SC, dense soil | SC, tanah keras"),
            new("SD", "SD, stiff soil | SD, tanah sedang"), new("SE", "SE, soft soil | SE, tanah lunak"),
        ]),
        ChoiceParameter.Of("risk", "Risk category | Kategori risiko", "II", "I", "II", "III", "IV"),
        new NumberParameter("storeys", "Storeys | Jumlah lantai", 10, 2, 25),
    ];

    public override SampleResult Run(SampleArguments p)
    {
        double ss = p.Number("ss"), s1 = p.Number("s1");
        var spectrum = new Sni1726Spectrum(ss, s1, p.Choice<SiteClass>("site"));
        var risk = p.Choice<RiskCategory>("risk");

        // Same hazard on every site class, for comparison.
        var curves = Enum.GetValues<SiteClass>().Where(s => s != SiteClass.SF).Select(site =>
        {
            var (t, sa) = new Sni1726Spectrum(ss, s1, site).Curve();
            return new ChartSeries(site.ToString(), t, sa, site == spectrum.Site ? SeriesStyle.Area : SeriesStyle.Line);
        }).ToArray();

        var parameters = SeismicDesignParameters.SpecialConcreteMomentFrame(risk);
        var storeys = Enumerable.Range(1, p.Integer("storeys")).Select(k => new Storey($"L{k}", 3.6 * k, 4000e3)).ToArray();
        ElfResult elf = EquivalentLateralForce.Compute(spectrum, parameters, storeys);
        var rows = elf.Storeys.OrderByDescending(s => s.Elevation).ToList();

        return new SampleResult()
            .Metrics(
                new("SDS", spectrum.Sds, 3, "g", detail: $"Fa = {spectrum.Fa:0.00}"),
                new("SD1", spectrum.Sd1, 3, "g", detail: $"Fv = {spectrum.Fv:0.00}"),
                new("Design category | Kategori desain", spectrum.DesignCategory(risk).ToString(), Detail: $"Ie = {parameters.Ie:0.00}"),
                new("Base shear | Gaya geser dasar", elf.Cs * storeys.Sum(s => s.Weight) / 1e3, 0, "kN", detail: $"Cs = {elf.Cs:0.0000}"))
            .Chart("Design spectrum by site class | Spektrum desain per kelas situs", "Period T (s) | Periode T (s)", "Sa (g)", curves,
                [
                    new ReferenceMark(spectrum.T0, "T0", Vertical: true), new ReferenceMark(spectrum.Ts, "Ts", Vertical: true),
                    new ReferenceMark(elf.Period, "T", Vertical: true),
                ],
                new LocalizedText($"The filled curve is your site, {spectrum.Site}. T is the building period.", $"Kurva berisi adalah situs Anda, {spectrum.Site}. T adalah periode bangunan."))
            .Bars("Storey forces | Gaya lantai", "kN", rows.Select(s => (LocalizedText)s.Name),
                [new("Lateral force Fx | Gaya lateral Fx", [.. rows.Select(s => s.Force / 1e3)])], horizontal: true, half: true)
            .Bars("Storey shear | Geser lantai", "kN", rows.Select(s => (LocalizedText)s.Name),
                [new("Shear Vx | Geser Vx", [.. rows.Select(s => s.Shear / 1e3)], SeriesPalette.Teal)], horizontal: true, half: true);
    }
}
