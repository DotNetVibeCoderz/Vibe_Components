# OilGas.Production

## Ringkasan

`OilGas.Production` mencakup kinerja sumur dan teknik produksi: kinerja aliran masuk (IPR), kinerja angkat vertikal (VLP) multifasa melalui traverse tekanan, analisis nodal beserta sensitivitasnya, analisis kurva penurunan (decline) dan peramalan produksi, serta desain pengangkatan buatan (ESP, gas lift kontinu, pompa angguk/sucker-rod, PCP). Data PVT sepanjang tubing diambil dari `OilGas.Thermo.BlackOilFluid`, sedangkan faktor gesekan dari `OilGas.Physics`.

## Fitur

- IPR: indeks produktivitas (termasuk J aliran radial Darcy), Vogel, Vogel komposit di atas/di bawah Pb, Fetkovich, backpressure gas (C & n), Jones-Blount-Glaze; fitting dari data uji; IPR invers
- VLP: Beggs & Brill (peta pola aliran, inklinasi, koreksi Payne) dan Hagedorn & Brown termodifikasi (aliran gelembung Griffith), integrasi kedalaman prediktor-korektor ke bawah atau ke atas dengan PVT black oil lokal dan profil temperatur linear
- Analisis nodal: titik potong IPR/VLP yang stabil, kurva tersampel, sensitivitas terhadap ID tubing, tekanan kepala sumur, dan water cut
- Decline: Arps eksponensial / hiperbolik / harmonik, hiperbolik termodifikasi (decline terminal), Duong; fitting Levenberg-Marquardt; EUR hingga batas ekonomis; peramalan dengan jadwal uptime/downtime
- Pengangkatan buatan: ESP (TDH, gesekan Hazen-Williams, jumlah stage, BHP, HP motor, hukum afinitas), gas lift (titik keseimbangan, kedalaman injeksi, GLR yang dibutuhkan dan laju injeksi via VLP), pompa angguk (PPRL/MPRL Mills/Craft-Holden, langkah plunger Marsh-Coberly, displacement, torsi, PRHP), PCP (laju vs rpm dengan slip, torsi, daya)

## Mulai cepat

```csharp
using OilGas.Production;
using OilGas.Thermo;

var fluid = new BlackOilFluid(apiGravity: 35, gasSpecificGravity: 0.75, solutionGorScfStb: 400, temperatureF: 180);
var ipr = CompositeVogelIpr.FromTest(reservoirPressurePsia: 3500, bubblePointPsia: 1800, testRate: 1500, testPwfPsia: 2700);
var tubing = new TubingString(LengthFt: 7000, InnerDiameterIn: 2.441);
var well = new WellSystem(ipr, fluid, tubing, new BeggsBrill(), wellheadPressurePsia: 150,
    wellheadTemperatureF: 100, bottomholeTemperatureF: 180, waterCut: 0.2);

OperatingPoint op = well.Solve();
Console.WriteLine($"q = {op.Rate:F0} STB/d pada pwf = {op.FlowingPressurePsia:F0} psia");
foreach (var c in well.TubingSizeSensitivity(1.995, 2.441, 2.992))
    Console.WriteLine($"ID {c.Value} in -> {c.Point.Rate:F0} STB/d");

// Fitting kurva decline + ramalan 5 tahun dengan downtime 5 %
double[] t = [0, 30, 61, 91, 122, 152, 183, 213, 244, 274, 305, 335];
double[] q = [1000, 940, 888, 842, 801, 764, 731, 700, 672, 646, 622, 600];
var fit = DeclineFit.FitArps(t, q);
double eur = Decline.Eur(fit.Model, economicLimitRate: 20);
var forecast = ProductionForecast.Generate(fit.Model, periods: 60, uptimeFraction: 0.95, economicLimitRate: 20);

// Desain ESP
var pump = new EspPumpCurve(BepRateBblD: 2000, BepHeadPerStageFt: 45, ShutoffHeadPerStageFt: 60, MaxRateBblD: 3200);
var esp = EspDesign.Design(new EspDesignInput(2000, PumpDepthFt: 6000, PumpIntakePressurePsia: 500,
    WellheadPressurePsia: 120, FluidSpecificGravity: 0.95, TubingInnerDiameterIn: 2.441, Pump: pump));
Console.WriteLine($"b={fit.Model.B:F2} EUR={eur:F0} TDH={esp.TotalDynamicHeadFt:F0} ft, {esp.Stages} stage, {esp.MotorHp:F0} hp");
```

Model decline memakai waktu dalam **hari** dan laju decline nominal per hari; gunakan `Decline.NominalFromEffective` dan `Decline.PerYearToPerDay` untuk konversi.

## API utama

| Tipe | Anggota | Keterangan |
|---|---|---|
| `IInflowModel` | `Rate(pwf)`, `FlowingPressure(q)`, `AbsoluteOpenFlow`, `Curve(n)` | Kontrak IPR |
| `ProductivityIndexIpr`, `VogelIpr`, `CompositeVogelIpr`, `FetkovichIpr`, `GasBackpressureIpr`, `JonesIpr` | `FromTest(...)` / `FromTests(...)` | Model IPR |
| `TubingString`, `FlowRates` | `FlowRates.FromLiquid(q, wc, gor)`, `FromGlr` | Geometri dan laju |
| `BeggsBrill`, `HagedornBrown` (`IMultiphaseCorrelation`) | `Gradient(in FlowConditions)`, `BeggsBrill.Pattern(λL, NFr)` | Gradien multifasa |
| `PressureTraverse` | `Run(rates, p, fromMd, toMd, Twh, Tbh)`, `BottomholePressure`, `WellheadPressure`, `Conditions` | Traverse VLP |
| `NodalAnalysis` | `Solve(inflow, outflowPwf)` | Penyelesaian nodal generik |
| `WellSystem` | `Solve()`, `OutflowPwf(q)`, `Curves(n)`, `TubingSizeSensitivity`, `WellheadPressureSensitivity`, `WaterCutSensitivity`, `With(...)` | Model sumur |
| `ArpsDecline`, `ModifiedHyperbolicDecline`, `DuongDecline` (`IDeclineModel`) | `Rate(t)`, `Cumulative(t)` | Model decline |
| `DeclineFit` | `FitArps(t, q, fixedType?)`, `FitDuong(t, q)` | Fitting |
| `Decline`, `ProductionForecast` | `Eur`, `TimeToRate`, `NominalFromEffective`; `Generate(model, periods, ...)` | EUR dan peramalan |
| `EspDesign`, `EspPumpCurve` | `Design(EspDesignInput)`, `HazenWilliamsFtPer100Ft`, `AtFrequency` | ESP |
| `GasLift` | `Design(well, q, pinj, ...)`, `CasingPressureAtDepthPsia` | Gas lift |
| `RodPump` | `Analyze(RodPumpInput)` | Pompa angguk |
| `ProgressingCavityPump` | `Rate`, `RequiredRpm`, `HydraulicTorqueFtLbf`, `ShaftHp` | PCP |

## Referensi

- Vogel, J.V. (1968). Inflow performance relationships for solution-gas drive wells. *JPT* 20.
- Fetkovich, M.J. (1973). The isochronal testing of oil wells. SPE 4529. Jones, L.G., Blount, E.M., Glaze, O.H. (1976). SPE 6133.
- Beggs, H.D., Brill, J.P. (1973). A study of two-phase flow in inclined pipes. *JPT* 25. Payne, G.A. dkk. (1979). *JPT* 31.
- Hagedorn, A.R., Brown, K.E. (1965). *JPT* 17. Brown, K.E. (1977). *The Technology of Artificial Lift Methods*. PennWell.
- Economides, M.J., Hill, A.D., Ehlig-Economides, C. (2013). *Petroleum Production Systems*, ed. ke-2.
- Arps, J.J. (1945). Analysis of decline curves. *Trans. AIME* 160. Duong, A.N. (2011). SPE 137748. Robertson, S. (1988). SPE 18731.
- Takacs, G. (2009). *Electrical Submersible Pumps Manual*. API RP 11L. Craft, B.C., Holden, W.R. *Well Design: Drilling and Production*.

---
*OilGas.Net — Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.*
