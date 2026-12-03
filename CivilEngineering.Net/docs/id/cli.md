# CLI dan server MCP

[English](../en/cli.md) | Bahasa Indonesia

`cenet` menjalankan CivilEngineering.Net dari baris perintah. Alat ini memeriksa model IFC, menganalisis rangka, mengolah medan, merencanakan saluran dan sinyal, serta menjawab pertanyaan teknik. `cenet` juga merupakan server Model Context Protocol (MCP), sehingga asisten AI seperti Claude dapat memakai perhitungan yang sama.

## Instalasi

```bash
dotnet tool install --global CivilEngineering.Cli
cenet --version
```

Untuk memasang dari hasil clone repositori:

```bash
dotnet pack tools/CivilEngineering.Cli -c Release
dotnet tool install --global CivilEngineering.Cli --add-source artifacts/packages
```

## Langkah pertama

```bash
cenet ifc sample -o office.ifc
cenet ifc clash office.ifc --clearance 0.05
cenet struct example -o portal.json
cenet struct analyze portal.json --report report.md
cenet ask "Hitung debit rencana metode rasional dengan C = 0,7, intensitas 100 mm/jam dan luas 12 ha"
```

## Ketentuan umum

- `--help` berlaku di setiap tingkat: `cenet --help`, `cenet ifc --help`, `cenet ifc clash --help`.
- `--lang id` mengubah bantuan dan pesan ke bahasa Indonesia. Atur `CENET_LANG=id` agar berlaku seterusnya. Nama kolom hasil tetap dalam bahasa Inggris.
- `--json` mencetak keluaran yang mudah diolah program. Pesan status dikirim ke stderr, sehingga stdout dapat diteruskan ke program lain.
- Warna hanya dipakai di terminal. Nonaktifkan dengan `--no-color` atau variabel `NO_COLOR`.
- Opsi angka memakai titik desimal: `0.002`, `5e6`. Satuan setiap opsi sudah tetap dan tertulis di bantuan.
- Perintah IFC menerima `sample` sebagai pengganti berkas, untuk mencoba tanpa model.

| Kode keluar | Arti |
|---|---|
| 0 | Berhasil |
| 1 | Perintah gagal, atau `ask` tidak dapat menjawab |
| 2 | Kesalahan penulisan perintah |
| 130 | Dibatalkan dengan Ctrl+C |

Pemeriksaan desain yang tidak lolos, misalnya batang yang melampaui kapasitas, adalah hasil perhitungan dan tetap keluar dengan kode 0. Di dalam skrip, baca kolom `ok` pada keluaran `--json`.

## Perintah

### units

```bash
cenet units convert 25 MPa kgf/cm2
cenet units convert 12 tf*m kN*m
cenet units list
```

### ifc

| Perintah | Kegunaan |
|---|---|
| `ifc sample -o office.ifc` | Menulis model kantor contoh tiga lantai |
| `ifc info <file>` | Skema, lantai, jumlah elemen, material |
| `ifc query <file> "<query>" [--limit n]` | Memilih elemen |
| `ifc clash <file> [--clearance 0.05] [--csv out.csv]` | Bentrokan fisik, dan elemen MEP yang terlalu dekat dengan struktur |
| `ifc qto <file> [--by type\|storey\|material] [--csv out.csv] [--items out.csv]` | Kuantitas per kelompok, atau per elemen |
| `ifc export <file> -o out.glb` | Konversi ke `.glb`, `.gltf`, atau `.json` Three.js |
| `ifc export <file> --tiles dir` | Menulis tileset 3D Tiles 1.1 |

```bash
cenet ifc query office.ifc "IfcWall[Pset_WallCommon.IsExternal=true]"
cenet ifc query office.ifc "IfcBeam[Storey='Level 2'][Qto_BeamBaseQuantities.Length>5]"
```

Operator kueri adalah `=`, `!=`, `<`, `<=`, `>`, `>=`, dan `~=` (mengandung).

### struct

| Perintah | Kegunaan |
|---|---|
| `struct example -o portal.json` | Menulis model contoh |
| `struct analyze <model>` | Analisis linear dan pemeriksaan baja SNI 1729 |
| `struct spectrum --ss --s1 --site` | Spektrum desain SNI 1726:2019 |
| `struct section ["WF 300x150"]` | Properti profil baja, atau katalognya |
| `struct steel --section --length --mu ...` | Memeriksa satu elemen baja |
| `struct beam --width --height --fc --mu ...` | Tulangan balok beton, SNI 2847 |

```bash
cenet struct analyze portal.json --combo "1.2D + 1.6L" --report report.md --json results.json
cenet struct spectrum --ss 0.8 --s1 0.4 --site SD --svg spectrum.svg
cenet struct steel --section "WF 300x150" --length 4 --mu 60 --vu 40
cenet struct beam --width 300 --height 500 --fc 30 --mu 150 --vu 120
```

Pada `struct analyze`, `--json` memerlukan nama berkas dan menulis hasil lengkap. `--json -` mencetak ringkasan sebagai JSON. Dengan `--combo`, pemeriksaan baja hanya memakai kombinasi tersebut.

### gis

```bash
cenet gis dem --synthetic -o dem.asc --size 200 --cell 10
cenet gis info dem.asc
cenet gis hillshade dem.asc -o shade.png --color --z 2
cenet gis slope dem.asc -o slope.png
cenet gis contours dem.asc --interval 5 -o contours.geojson
cenet gis transform --from 4326 --to 32748 106.8272 -6.1754
```

Grid elevasi memakai format Esri ASCII (`.asc`). `gis slope` juga dapat menulis `.asc`, dan `gis contours` juga dapat menulis `.svg`. Koordinat geografis ditulis bujur dahulu, lalu lintang.

### hydro

```bash
cenet hydro frequency --series rain.csv --periods 2,10,50
cenet hydro idf --r24 120
cenet hydro idf --series rain.csv --periods 2,10,25 --svg idf.svg
cenet hydro rational --c 0.7 --i 100 --area 12
cenet hydro rational --c 0.6 --area 50 --r24 120 --length 1000 --slope 0.01
cenet hydro size --q 2.5 --slope 0.002
cenet hydro manning --width 3 --depth 1.5 --slope 0.001 --n 0.013
```

Data hujan berisi satu tahun per baris. Kolom terakhir adalah hujan harian maksimum tahunan dalam mm, dan baris judul diperbolehkan. Luas dinyatakan dalam hektar.

### solar dan green

```bash
cenet solar position --lat -6.2 --lon 106.82 --date 2026-06-21 --time 14:00 --tz 7
cenet solar sunpath --lat -6.2 --lon 106.82 --svg sunpath.svg
cenet green ottv --facade West=200/80 --facade North=150/30 --sc 0.4
cenet green ship EEC1=15 EEC2=4 WAC1=8 ASD5=3
```

`green ottv` menerima setiap fasad sebagai `orientasi=luas dinding/luas kaca` dalam m², dan luas dinding sudah termasuk kaca. Orientasi ditulis dalam bahasa Inggris, misalnya `West` atau `NorthEast`. `green ship` tanpa argumen menampilkan daftar kredit GREENSHIP. Perintah ini menganggap semua prasyarat terpenuhi.

### transport

```bash
cenet transport webster --phase NS=700/1800 --phase EW=500/1800
cenet transport pkji --type 4/2T --flow 2500 --friction low --city 2
cenet transport pavement --esal 5e6 --cbr 6
```

### cost

```bash
cenet cost estimate office.ifc
cenet cost estimate office.ifc --rates rates.json --overhead 10 --tax 11
cenet cost rates
```

Harga satuan bawaan bersifat **ilustratif, bukan harga AHSP resmi**, dan tidak layak dipakai untuk tender atau anggaran. Berikan harga Anda sendiri dalam berkas JSON:

```json
{
  "currency": "IDR",
  "source": "Harga satuan, Bandung 2026",
  "replaceDefaults": false,
  "rates": [
    { "code": "CON-02", "description": "Balok beton bertulang", "ifcType": "IfcBeam", "material": "concrete", "basis": "volume", "rate": 6100000 }
  ]
}
```

Nilai `basis` adalah `volume`, `area`, `length`, `count`, atau `steelMass`. Setiap elemen memakai harga pertama yang cocok, dan harga Anda didahulukan dari harga bawaan. Atur `replaceDefaults` ke `true` agar hanya harga Anda yang dipakai. Elemen tanpa harga ditampilkan pada bagian "Unpriced".

### twin

```bash
cenet twin demo --minutes 10 --delay 300
```

Demo ini mengalirkan data jembatan sintetis melalui runtime digital twin. Di tengah simulasi, regangan melonjak dan kekakuan jembatan turun. Keluarannya menampilkan peringatan dan penurunan frekuensi alami.

### ask

```bash
cenet ask "Cek profil WF 300x150 dengan momen 60 kNm dan bentang 4 m"
cenet ask "Hitung debit rencana metode rasional dengan C = 0,7, intensitas 100 mm/jam dan luas 12 ha"
cenet ask --provider anthropic --verbose "Ringkas office.ifc dan sebutkan bentrokannya"
```

Tanpa model bahasa, `ask` bekerja secara offline. Perintah ini mengenali kata kunci bahasa Indonesia dan Inggris, membaca angka beserta satuannya, menjalankan satu alat, dan menampilkan semua nilai yang diasumsikan. Jika ada masukan yang kurang, `ask` menyebutkannya. Dalam pertanyaan, koma desimal boleh dipakai. Ajukan pertanyaan yang tidak dikenali untuk melihat daftar pertanyaan yang didukung.

Dengan model bahasa, model memilih agen, lalu agen memanggil alat. Pertanyaan Anda dan hasil alat, termasuk data dari berkas Anda, dikirim ke penyedia model tersebut. Gunakan `--offline` untuk mencegahnya.

Penyedia diambil dari variabel berikut, atau dari `--provider` dan `--model`:

| Penyedia | Variabel |
|---|---|
| `anthropic` | `ANTHROPIC_API_KEY`, dan `ANTHROPIC_WORKSPACE_ID` bila key tidak terikat ke satu workspace |
| `openai` | `OPENAI_API_KEY` |
| `azure` | `AZURE_OPENAI_ENDPOINT`, `AZURE_OPENAI_KEY`, `AZURE_OPENAI_DEPLOYMENT` |
| `gemini` | `GEMINI_API_KEY` |
| `ollama` | `OLLAMA_BASE_URL`, `OLLAMA_MODEL` |
| `openai-compatible` | `OPENAI_BASE_URL`, `OPENAI_MODEL`, dan `OPENAI_API_KEY` jika diperlukan |

`CENET_LLM_PROVIDER` dan `CENET_LLM_MODEL` menentukan nilai bawaan. Klien model dijelaskan di [AI dan agen](ai-agents.md).

### rag

```bash
cenet rag ask --docs docs/ "Berapa selimut beton untuk fondasi?"
```

`rag ask` mencari di berkas `.md` dan `.txt` dalam sebuah folder dan menjawab disertai sumber. Secara offline, perintah ini mengutip kalimat yang paling cocok.

## Server MCP

`cenet mcp` memakai Model Context Protocol melalui stdin dan stdout. Asisten AI yang akan menjalankannya, jadi Anda tidak perlu menjalankannya sendiri.

**Claude Code**

```bash
claude mcp add cenet -- cenet mcp
```

**Claude Desktop**: buka Settings, Developer, Edit Config, lalu tambahkan server ke `claude_desktop_config.json`. Setelah itu, jalankan ulang Claude Desktop.

```json
{
  "mcpServers": {
    "cenet": {
      "command": "cenet",
      "args": ["mcp", "--root", "C:\\Projects\\models"]
    }
  }
}
```

Jika asisten tidak menemukan `cenet`, tulis jalur lengkapnya: `C:\\Users\\<anda>\\.dotnet\\tools\\cenet.exe` di Windows, `/home/<anda>/.dotnet/tools/cenet` di Linux, atau `/Users/<anda>/.dotnet/tools/cenet` di macOS.

Semua alat hanya membaca berkas. Dengan `--root`, alat hanya dapat membaca isi folder tersebut, dan jalur relatif dimulai dari sana. Tanpa opsi ini, alat dapat membuka berkas `.ifc` atau `.json` apa pun yang dapat dibaca oleh akun Anda.

| Bidang | Alat |
|---|---|
| Struktur | `structural_analyze_model`, `structural_design_spectrum`, `structural_steel_section`, `structural_steel_member_check`, `structural_concrete_beam` |
| BIM | `bim_summary`, `bim_query`, `bim_clash`, `bim_quantity_takeoff` |
| Hidrologi | `hydrology_frequency_analysis`, `hydrology_idf`, `hydrology_rational`, `hydrology_channel_sizing`, `hydrology_manning_flow` |
| Lingkungan | `environment_solar_position`, `environment_ottv`, `environment_greenship` |
| Transportasi | `transport_webster`, `transport_pkji_capacity`, `transport_aashto93` |
| Biaya | `cost_estimate`, `cost_unit_rates` |
| Umum | `convert_units` |

Untuk memeriksa server secara manual, kirimkan satu baris JSON:

```bash
echo '{"jsonrpc":"2.0","id":1,"method":"tools/list"}' | cenet mcp
```

Server mendukung protokol versi 2024-11-05, 2025-03-26, 2025-06-18, dan 2025-11-25.

## Memakai agen di program Anda

```csharp
using CivilEngineering.Agents;

var copilot = new EngineeringCopilot();   // offline; berikan ILlmClient untuk memakai model bahasa
CopilotAnswer answer = await copilot.AskAsync("Kurva IDF Mononobe untuk R24 = 120 mm");
Console.WriteLine(answer.Text);
```

`EngineeringAgents.CreateToolRegistry()` mengembalikan semua alat di atas untuk dipakai di agent loop Anda sendiri.

Hasil perhitungan membantu insinyur yang kompeten dan tidak menggantikan pemeriksaannya.

---

Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil
