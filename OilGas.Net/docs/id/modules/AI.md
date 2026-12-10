# OilGas.AI

## Ringkasan

`OilGas.AI` menyediakan machine learning yang diimplementasikan murni dalam C# (tanpa paket eksternal, ramah AOT) beserta model migas siap pakai dan copilot LLM. Inti ML mencakup regresi linear/ridge/logistik, k-means, decision tree CART, random forest, gradient-boosted tree, isolation forest dan detektor anomali streaming, peramalan Holt / Holt-Winters / ARIMA-lite, rekayasa fitur dan metrik. Model domain menangani peramalan produksi, prediksi kegagalan ESP dan RUL, optimasi ROP pemboran, prediksi permeabilitas dari log, serta virtual flow metering. `OilGasCopilot` berkomunikasi dengan API Chat Completions apa pun yang kompatibel dengan OpenAI, dengan tool calling ke model C# Anda; klien Hugging Face Inference juga disertakan.

## Fitur

- **Supervised**: `LinearRegression` (OLS/ridge), `LogisticRegression`, `DecisionTreeRegressor/Classifier` (CART, variansi/Gini), `RandomForestRegressor/Classifier` (bagging paralel, feature importance, ketidakpastian), `GradientBoostingRegressor`
- **Unsupervised / anomali**: `KMeans` (k-means++), `IsolationForest`, detektor streaming `ZScoreDetector`, `EwmaDetector`, `ThresholdDetector` (`IStreamingAnomalyDetector`)
- **Deret waktu**: `HoltLinear`, `HoltWinters` (aditif/multiplikatif, penyesuaian parameter dengan Nelder–Mead), `ArimaLite` (AR(p) dengan differencing orde-d)
- **Utilitas**: `FeatureEngineering` (matriks lag, lag, diff, rolling mean/std/min/max), `DataSplit.TrainTestSplit`, `Standardizer`, `Metrics` (RMSE, MAE, MAPE, R², akurasi, presisi, recall, F1, confusion matrix)
- **Domain** (`OilGas.AI.Domain`): `ProductionForecaster` (hibrida Arps + residual AR, pita P10/P90, EUR), `EquipmentFailurePredictor` + `RemainingUsefulLife`, `RopOptimizer` (random forest + particle swarm / Nelder–Mead dalam batas dan kendala), `ReservoirPropertyPredictor` (permeabilitas dari porositas/GR/densitas/resistivitas), `VirtualFlowMeter` (ridge atau boosting pada fitur persamaan choke + penghalusan Kalman), generator `SyntheticData`
- **LLM** (`OilGas.AI.Llm`): `OpenAiChatClient` (Utf8JsonWriter/JsonDocument, tools, streaming SSE), `OilGasCopilot` (system prompt teknik perminyakan, loop eksekusi tool otomatis), `ToolRegistry`/`CopilotTool`, `CopilotTools` (Arps, risiko ESP, optimasi ROP, permeabilitas), `HuggingFaceClient` (text generation, feature extraction). Konfigurasi hanya melalui parameter atau variabel lingkungan `OILGAS_LLM_API_KEY`, `OILGAS_LLM_BASE_URL`, `OILGAS_LLM_MODEL`, `HF_TOKEN`.

## Mulai cepat

```csharp
using OilGas.AI;
using OilGas.AI.Domain;
using OilGas.AI.Llm;

// Peramalan produksi (hibrida berbasis decline)
var (days, rates) = SyntheticData.DeclineSeries(days: 540, qi: 1500, di: 0.003, b: 0.6);
var pf = new ProductionForecaster().Fit(days, rates);
var fc = pf.Forecast(horizonDays: 365);
Console.WriteLine($"qi={pf.Decline!.Qi:F0} b={pf.Decline.B:F2}; rate in 1 y {fc.Rate[^1]:F0} (P90 {fc.Low[^1]:F0}–P10 {fc.High[^1]:F0}) bbl/d; EUR {pf.Eur(50):F0} bbl");

// Risiko kegagalan ESP dan optimasi ROP
var esp = EquipmentFailurePredictor.TrainSynthetic();
double pFail = esp.FailureProbability(new EquipmentCondition(Vibration: 6.5, MotorCurrent: 62, MotorTemperature: 285, IntakePressure: 750, Frequency: 55));
var rop = RopOptimizer.TrainSynthetic();
var best = rop.Optimize(new DrillingConditions(Wob: 15, Rpm: 90, FlowRate: 700, Depth: 9000, RockStrength: 11000, MudWeight: 10.5), (5, 45), (60, 200));
Console.WriteLine($"P(fail)={pFail:P0}; WOB {best.Wob:F1} klbf, RPM {best.Rpm:F0} → ROP +{best.ImprovementPercent:F0} %");

// Deteksi anomali streaming
var ewma = new EwmaDetector(lambda: 0.2, l: 3);
foreach (var v in new[] { 1.5, 1.6, 1.4, 1.5, 1.6, 1.5, 2.6, 2.7 }) if (ewma.Update(v).IsAnomaly) Console.WriteLine($"anomaly at {v}");

// Copilot LLM dengan tool calling (API key dari OILGAS_LLM_API_KEY)
var copilot = OilGasCopilot.FromEnvironment(CopilotTools.CreateDefault(esp, rop));
copilot.ToolInvoked += (call, result) => Console.WriteLine($"tool {call.Name} → {result}");
if (Environment.GetEnvironmentVariable(LlmOptions.ApiKeyVariable) is not null)
    Console.WriteLine(await copilot.AskAsync("Well A: qi 1200 bbl/d, Di 0.002/d, b 0.5. What rate after 2 years?"));
```

## API utama

| Tipe | Anggota utama |
|---|---|
| `IRegressor` / `IClassifier` | `Fit(double[][] x, double[]/int[] y)`, `Predict(ReadOnlySpan<double>)`, `PredictProba`, `PredictMany` |
| `LinearRegression(ridgeLambda)`, `LogisticRegression(l2, lr, iterations)` | `Weights`, `Intercept`, `ProbabilityPositive` |
| `RandomForestRegressor/Classifier(ForestOptions)`, `GradientBoostingRegressor(estimators, lr, depth, subsample)` | `FeatureImportances`, `PredictWithUncertainty`, `TrainingLoss` |
| `KMeans(k)`, `IsolationForest(trees, sampleSize, contamination)` | `Fit`, `Predict`, `Centroids`, `Inertia`; `Score`, `IsAnomaly`, `Threshold` |
| `ZScoreDetector`, `EwmaDetector`, `ThresholdDetector` | `Update(value)` → `AnomalyResult(IsAnomaly, Score, Expected, Value)`, `Reset` |
| `HoltLinear`, `HoltWinters`, `ArimaLite(p, d)` | `Fit`, `FitOptimal`, `Forecast(h)` |
| `ProductionForecaster` | `Fit(days, rates)`, `Forecast(horizonDays)`, `Eur(limit)`, `Decline` (`ArpsParameters`) |
| `EquipmentFailurePredictor`, `RemainingUsefulLife` | `Train`, `FailureProbability`, `Evaluate`, `TrainSynthetic`; `Estimate(t, hi, threshold)` |
| `RopOptimizer`, `ReservoirPropertyPredictor`, `VirtualFlowMeter` | `Train`, `PredictRop`/`Optimize`; `PredictPermeability`; `Estimate`, `EstimateRaw` |
| `OpenAiChatClient`, `OilGasCopilot` | `CompleteAsync(messages, tools)`, `StreamAsync`; `AskAsync`, `AskStreamingAsync`, `History`, `ToolInvoked`, `FromEnvironment` |
| `ToolRegistry`, `CopilotTools`, `HuggingFaceClient` | `Register(name, description, schemaJson, handler)`, `Invoke`; `CreateDefault`; `TextGenerationAsync`, `FeatureExtractionAsync` |

## Referensi

- Breiman, L. dkk. (1984), *Classification and Regression Trees*; Breiman, L. (2001), *Random Forests*; Friedman, J.H. (2001), *Greedy Function Approximation: A Gradient Boosting Machine*
- Liu, F.T., Ting, K.M., Zhou, Z.-H. (2008), *Isolation Forest*
- Hyndman, R.J., Athanasopoulos, G., *Forecasting: Principles and Practice* (Holt, Holt-Winters, ARIMA)
- Arps, J.J. (1945), *Analysis of Decline Curves*, Trans. AIME
- Model ROP Bingham (1965) dan Bourgoyne & Young (1974); transformasi permeabilitas Timur (1968) / Coates
- Referensi API OpenAI Chat Completions (tool calling, streaming)

---
*OilGas.Net — Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.*
