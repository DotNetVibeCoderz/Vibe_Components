using CivilEngineering.Core;
using CivilEngineering.Gallery.Shared;

namespace CivilEngineering.Gallery.Desktop.Services;

/// <summary>Interface texts in both languages. The wording follows the web gallery so the two read as one product.</summary>
public static class Ui
{
    public static readonly LocalizedText
        Gallery = "Gallery | Galeri",
        Home = "All samples | Semua contoh",
        About = "About | Tentang",
        Search = "Search samples | Cari contoh",
        NoMatch = "No sample matches. Try “flood”, “IFC” or “SNI 1726”. | Tidak ada contoh yang cocok. Coba “banjir”, “IFC”, atau “SNI 1726”.",
        Theme = "Switch between light and dark | Ganti terang dan gelap",
        Back = "Back (Alt+Left) | Kembali (Alt+Kiri)",
        LanguageLabel = "Language | Bahasa",

        HeroTitle = "Every line on this section is something you can compute. | Setiap garis pada potongan ini bisa Anda hitung.",
        HeroText = "CivilEngineering.Net covers terrain, water, structures, roads, buildings and climate in one .NET framework. Open a sample, change its inputs, and read the C# that produced the answer. | " +
                   "CivilEngineering.Net mencakup medan, air, struktur, jalan, bangunan, dan iklim dalam satu framework .NET. Buka contoh, ubah masukannya, lalu baca kode C# yang menghasilkan jawabannya.",
        HeroStart = "Open a building model | Buka model bangunan",
        HeroFlood = "Simulate a flood | Simulasikan banjir",
        RowDomain = "Domain | Bidang",
        RowStation = "Station | Stasiun",
        RowGround = "Ground (m) | Tanah (m)",
        RowSamples = "Samples | Contoh",
        Directory = "Samples by domain | Contoh per bidang",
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
        BlockFailed = "This part of the result could not be shown: | Bagian hasil ini tidak dapat ditampilkan:",
        Copy = "Copy code | Salin kode",
        Copied = "Copied | Tersalin",
        CodeNote = "This is the code that produced the result. Parameters arrive in p. | Inilah kode yang menghasilkan hasil tersebut. Parameter diterima lewat p.",
        Module = "Package | Paket",
        Tags = "Topics | Topik",
        Source = "Source file | Berkas sumber",
        Related = "More in this domain | Lainnya di bidang ini",
        Save = "Save | Simpan",
        Saved = "Saved to | Tersimpan di",
        SaveFailed = "The file could not be saved: | Berkas tidak dapat disimpan:",
        ShowAllRows = "Show all rows | Tampilkan semua baris",

        Orbit = "Drag to orbit, right-drag to pan, scroll to zoom, click an element to inspect | Geser untuk memutar, geser kanan untuk menggeser, gulir untuk zoom, klik elemen untuk memeriksa",
        Fit = "Fit to view | Paskan tampilan",
        Spin = "Turn | Putar",
        ClosePanel = "Close properties | Tutup properti",
        LoadingModel = "Loading model… | Memuat model…",
        NoGpu = "The 3D view needs a graphics card with DirectX 12, Vulkan or Metal, and none could be started on this computer. The rest of the result is unaffected. | Tampilan 3D memerlukan kartu grafis dengan DirectX 12, Vulkan, atau Metal, dan tidak ada yang dapat dijalankan di komputer ini. Bagian hasil lainnya tetap tampil.",
        ModelFailed = "The 3D model could not be loaded: | Model 3D tidak dapat dimuat:",
        Play = "Play | Putar",
        Pause = "Pause | Jeda",
        Speed = "Speed | Kecepatan",

        StatusGood = "OK",
        StatusWarning = "Check | Periksa",
        StatusCritical = "Not OK | Tidak OK",

        AboutTagline = new(FrameworkInfo.Tagline, "Framework lengkap Open BIM, GIS, analisis struktur, simulasi lingkungan, dan digital twin untuk .NET"),
        Credit = new(FrameworkInfo.CreditEnglish, FrameworkInfo.CreditIndonesian),
        AboutText = new("""
            # What this gallery shows
            Each sample is one C# class that calls the framework and returns numbers, charts, drawings and 3D models. The same classes run in this desktop gallery and in the web gallery. The Code tab reads the file that was compiled, so what you copy is what ran.

            # Using the packages
            Every package targets .NET 10 and works on Windows, Linux and macOS. Packages depend on the .NET base library only; optional native kernels written in Rust speed up large solves and fall back to managed code when they are missing.

            # Before you build something real
            Results follow the standards named on each sample (SNI, AISC, ACI, Eurocode, ISO). Example inputs, rainfall records, terrain and sensor data are synthetic. A licensed engineer must verify any calculation used in design or construction.

            # Open-source components
            The window is built with Avalonia UI (MIT) and 3D models are drawn by ThreeNet, a Rust and wgpu renderer by Gravicode Studios. Text is set in Overpass and Overpass Mono (SIL Open Font License), a typeface drawn from the lettering of road signs.
            """, """
            # Isi galeri ini
            Setiap contoh adalah satu kelas C# yang memanggil framework dan mengembalikan angka, grafik, gambar, dan model 3D. Kelas yang sama berjalan di galeri desktop ini dan di galeri web. Tab Kode membaca berkas yang dikompilasi, jadi yang Anda salin adalah yang dijalankan.

            # Memakai paketnya
            Setiap paket menargetkan .NET 10 dan berjalan di Windows, Linux, dan macOS. Paket hanya bergantung pada pustaka dasar .NET; kernel native opsional yang ditulis dengan Rust mempercepat perhitungan besar dan digantikan kode managed bila tidak tersedia.

            # Sebelum dipakai pada proyek nyata
            Hasil mengikuti standar yang disebut pada tiap contoh (SNI, AISC, ACI, Eurocode, ISO). Masukan contoh, data hujan, medan, dan sensor bersifat sintetis. Perhitungan untuk desain atau konstruksi wajib diverifikasi insinyur berlisensi.

            # Komponen sumber terbuka
            Jendela dibangun dengan Avalonia UI (MIT) dan model 3D digambar oleh ThreeNet, renderer Rust dan wgpu dari Gravicode Studios. Teks memakai Overpass dan Overpass Mono (SIL Open Font License), huruf yang diturunkan dari rambu jalan.
            """);

    public static LocalizedText SampleCount(int n) => new(n == 1 ? "1 sample" : $"{n} samples", $"{n} contoh");
}
