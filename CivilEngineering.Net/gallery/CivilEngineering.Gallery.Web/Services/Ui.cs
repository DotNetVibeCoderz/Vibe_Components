using CivilEngineering.Core;
using CivilEngineering.Gallery.Shared;

namespace CivilEngineering.Gallery.Web.Services;

/// <summary>Interface texts in both languages.</summary>
public static class Ui
{
    public static readonly LocalizedText
        Gallery = "Gallery | Galeri",
        Home = "All samples | Semua contoh",
        About = "About | Tentang",
        Search = "Search samples | Cari contoh",
        ClearSearch = "Clear search | Hapus pencarian",
        NoMatch = "No sample matches. Try “flood”, “IFC” or “SNI 1726”. | Tidak ada contoh yang cocok. Coba “banjir”, “IFC”, atau “SNI 1726”.",
        Menu = "Menu",
        CloseMenu = "Close menu | Tutup menu",
        Skip = "Skip to content | Lompat ke isi",
        LanguageLabel = "Language | Bahasa",
        Theme = "Switch between light and dark | Ganti terang dan gelap",
        Breadcrumb = "You are here | Anda di sini",

        HeroTitle = "Every line on this section is something you can compute. | Setiap garis pada potongan ini bisa Anda hitung.",
        HeroText = "CivilEngineering.Net covers terrain, water, structures, roads, buildings and climate in one .NET framework. Open a sample, change its inputs, and read the C# that produced the answer. | " +
                   "CivilEngineering.Net mencakup medan, air, struktur, jalan, bangunan, dan iklim dalam satu framework .NET. Buka contoh, ubah masukannya, lalu baca kode C# yang menghasilkan jawabannya.",
        HeroStart = "Open a building model | Buka model bangunan",
        HeroFlood = "Simulate a flood | Simulasikan banjir",
        SectionAlt = "Long section from a mountain through a river, bridge and road to a city. Each column opens one domain. | Potongan memanjang dari gunung melewati sungai, jembatan, dan jalan sampai kota. Setiap kolom membuka satu bidang.",
        RowDomain = "Domain | Bidang",
        RowStation = "Station | Stasiun",
        RowGround = "Ground (m) | Tanah (m)",
        RowSamples = "Samples | Contoh",
        Directory = "Samples by domain | Contoh per bidang",
        SeeAll = "See all | Lihat semua",
        ModulesTitle = "What the framework is made of | Isi framework ini",
        ModulesText = "Thirteen packages, each usable on its own. A package depends only on the rows below it. | Tiga belas paket yang dapat dipakai sendiri-sendiri. Sebuah paket hanya bergantung pada baris di bawahnya.",
        LayerAi = "Assistance | Asistensi",
        LayerDomain = "Engineering domains | Bidang rekayasa",
        LayerOutput = "Models and drawings | Model dan gambar",
        LayerCore = "Foundation | Fondasi",

        Result = "Result | Hasil",
        Code = "Code | Kode",
        Inputs = "Inputs | Masukan",
        NoInputs = "This sample has no inputs. | Contoh ini tidak memiliki masukan.",
        Reset = "Reset inputs | Kembalikan masukan",
        Calculating = "Calculating… | Menghitung…",
        CalculatedIn = "Calculated in | Dihitung dalam",
        Failed = "The sample stopped with an error. Reset the inputs, or try a value closer to the default. | Contoh berhenti karena kesalahan. Kembalikan masukan, atau coba nilai yang lebih dekat ke nilai awal.",
        Copy = "Copy code | Salin kode",
        Copied = "Copied | Tersalin",
        CodeNote = "This is the code that produced the result. Parameters arrive in p. | Inilah kode yang menghasilkan hasil tersebut. Parameter diterima lewat p.",
        Module = "Package | Paket",
        Tags = "Topics | Topik",
        Source = "Source file | Berkas sumber",
        Related = "More in this domain | Lainnya di bidang ini",
        Download = "Download | Unduh",
        ShowAllRows = "Show all rows | Tampilkan semua baris",

        Orbit = "Drag to orbit, scroll to zoom, click to inspect | Geser untuk memutar, gulir untuk zoom, klik untuk memeriksa",
        Fit = "Fit to view | Paskan tampilan",
        Edges = "Edges | Garis tepi",
        ClosePanel = "Close properties | Tutup properti",
        LoadingModel = "Loading model… | Memuat model…",
        ModelFailed = "The 3D view could not start. Check that WebGL is enabled in this browser. | Tampilan 3D tidak dapat dimulai. Pastikan WebGL aktif di peramban ini.",
        Play = "Play | Putar",
        Pause = "Pause | Jeda",
        Frame = "Time | Waktu",
        Speed = "Speed | Kecepatan",

        StatusGood = "OK",
        StatusWarning = "Check | Periksa",
        StatusCritical = "Not OK | Tidak OK",

        NotFoundTitle = "This page is not on the plan. | Halaman ini tidak ada di denah.",
        NotFoundText = "The address does not match a sample or a domain. | Alamat ini tidak cocok dengan contoh atau bidang mana pun.",
        BackHome = "Go to all samples | Ke semua contoh",
        ErrorTitle = "The page could not be shown. | Halaman tidak dapat ditampilkan.",
        ErrorText = "Reload the page. If it happens again, open the sample with its default inputs. | Muat ulang halaman. Bila terjadi lagi, buka contoh dengan masukan awal.",
        Credit = new(FrameworkInfo.CreditEnglish, FrameworkInfo.CreditIndonesian);

    public static LocalizedText SampleCount(int n) => new(n == 1 ? "1 sample" : $"{n} samples", $"{n} contoh");
}
