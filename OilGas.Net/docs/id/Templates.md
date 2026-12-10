# Template proyek

```bash
dotnet new install OilGas.Templates
```

| Nama singkat | Membuat | Memakai |
|---|---|---|
| `oilgas-console` | Studi sumur di konsol: PVT → analisis nodal → peramalan decline → `report.html` | Production, Visualization |
| `oilgas-blazor` | Dashboard Blazor Server gaya HMI ISA-101 dengan tren live | Visualization, Production |
| `oilgas-avalonia` | Aplikasi desktop Avalonia dengan grafik analisis nodal | Avalonia, Svg.Skia, Production |
| `oilgas-plugin` | Library `IOilGasPlugin` dengan kalkulator terdaftar | Core |

```bash
dotnet new oilgas-console -n StudiSumur && cd StudiSumur && dotnet run
```

---
*OilGas.Net — Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.*
