# OilGas.AI

## Overview

`OilGas.AI` provides machine learning implemented in pure C# (no external packages, AOT-friendly) plus ready-to-use oil & gas models and an LLM copilot. The ML core covers linear/ridge/logistic regression, k-means, CART decision trees, random forests, gradient-boosted trees, isolation forest and streaming anomaly detectors, Holt / Holt-Winters / ARIMA-lite forecasting, feature engineering and metrics. Domain models address production forecasting, ESP failure prediction and RUL, drilling ROP optimisation, permeability prediction from logs and virtual flow metering. The `OilGasCopilot` talks to any OpenAI-compatible Chat Completions API with tool calling into your C# models; a Hugging Face Inference client is included.

## Features

- **Supervised**: `LinearRegression` (OLS/ridge), `LogisticRegression`, `DecisionTreeRegressor/Classifier` (CART, variance/Gini), `RandomForestRegressor/Classifier` (parallel bagging, feature importances, uncertainty), `GradientBoostingRegressor`
- **Unsupervised / anomaly**: `KMeans` (k-means++), `IsolationForest`, streaming `ZScoreDetector`, `EwmaDetector`, `ThresholdDetector` (`IStreamingAnomalyDetector`)
- **Time series**: `HoltLinear`, `HoltWinters` (additive/multiplicative, Nelder–Mead parameter fitting), `ArimaLite` (AR(p) with d-th differencing)
- **Utilities**: `FeatureEngineering` (lag matrix, lags, diff, rolling mean/std/min/max), `DataSplit.TrainTestSplit`, `Standardizer`, `Metrics` (RMSE, MAE, MAPE, R², accuracy, precision, recall, F1, confusion matrix)
- **Domain** (`OilGas.AI.Domain`): `ProductionForecaster` (Arps + AR residual hybrid, P10/P90 band, EUR), `EquipmentFailurePredictor` + `RemainingUsefulLife`, `RopOptimizer` (random forest + particle swarm / Nelder–Mead within bounds and constraints), `ReservoirPropertyPredictor` (permeability from porosity/GR/density/resistivity), `VirtualFlowMeter` (ridge or boosting on choke-equation features + Kalman smoothing), `SyntheticData` generators
- **LLM** (`OilGas.AI.Llm`): `OpenAiChatClient` (Utf8JsonWriter/JsonDocument, tools, SSE streaming), `OilGasCopilot` (petroleum-engineering system prompt, automatic tool execution loop), `ToolRegistry`/`CopilotTool`, `CopilotTools` (Arps, ESP risk, ROP optimisation, permeability), `HuggingFaceClient` (text generation, feature extraction). Configuration only via parameters or environment variables `OILGAS_LLM_API_KEY`, `OILGAS_LLM_BASE_URL`, `OILGAS_LLM_MODEL`, `HF_TOKEN`.

## Quick start

```csharp
using OilGas.AI;
using OilGas.AI.Domain;
using OilGas.AI.Llm;

// Production forecast (decline-aware hybrid)
var (days, rates) = SyntheticData.DeclineSeries(days: 540, qi: 1500, di: 0.003, b: 0.6);
var pf = new ProductionForecaster().Fit(days, rates);
var fc = pf.Forecast(horizonDays: 365);
Console.WriteLine($"qi={pf.Decline!.Qi:F0} b={pf.Decline.B:F2}; rate in 1 y {fc.Rate[^1]:F0} (P90 {fc.Low[^1]:F0}–P10 {fc.High[^1]:F0}) bbl/d; EUR {pf.Eur(50):F0} bbl");

// ESP failure risk and ROP optimisation
var esp = EquipmentFailurePredictor.TrainSynthetic();
double pFail = esp.FailureProbability(new EquipmentCondition(Vibration: 6.5, MotorCurrent: 62, MotorTemperature: 285, IntakePressure: 750, Frequency: 55));
var rop = RopOptimizer.TrainSynthetic();
var best = rop.Optimize(new DrillingConditions(Wob: 15, Rpm: 90, FlowRate: 700, Depth: 9000, RockStrength: 11000, MudWeight: 10.5), (5, 45), (60, 200));
Console.WriteLine($"P(fail)={pFail:P0}; WOB {best.Wob:F1} klbf, RPM {best.Rpm:F0} → ROP +{best.ImprovementPercent:F0} %");

// Streaming anomaly detection
var ewma = new EwmaDetector(lambda: 0.2, l: 3);
foreach (var v in new[] { 1.5, 1.6, 1.4, 1.5, 1.6, 1.5, 2.6, 2.7 }) if (ewma.Update(v).IsAnomaly) Console.WriteLine($"anomaly at {v}");

// LLM copilot with tool calling (API key from OILGAS_LLM_API_KEY)
var copilot = OilGasCopilot.FromEnvironment(CopilotTools.CreateDefault(esp, rop));
copilot.ToolInvoked += (call, result) => Console.WriteLine($"tool {call.Name} → {result}");
if (Environment.GetEnvironmentVariable(LlmOptions.ApiKeyVariable) is not null)
    Console.WriteLine(await copilot.AskAsync("Well A: qi 1200 bbl/d, Di 0.002/d, b 0.5. What rate after 2 years?"));
```

## Key API

| Type | Key members |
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

## References

- Breiman, L. et al. (1984), *Classification and Regression Trees*; Breiman, L. (2001), *Random Forests*; Friedman, J.H. (2001), *Greedy Function Approximation: A Gradient Boosting Machine*
- Liu, F.T., Ting, K.M., Zhou, Z.-H. (2008), *Isolation Forest*
- Hyndman, R.J., Athanasopoulos, G., *Forecasting: Principles and Practice* (Holt, Holt-Winters, ARIMA)
- Arps, J.J. (1945), *Analysis of Decline Curves*, Trans. AIME
- Bingham, M.G. (1965) and Bourgoyne & Young (1974) ROP models; Timur (1968) / Coates permeability transforms
- OpenAI Chat Completions API reference (tool calling, streaming)

---
*OilGas.Net — Made by Gravicode Studios, led by Kang Fadhil.*
