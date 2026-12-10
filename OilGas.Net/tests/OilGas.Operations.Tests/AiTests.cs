using System.Net;
using System.Text;
using System.Text.Json;
using OilGas.AI;
using OilGas.AI.Domain;
using OilGas.AI.Llm;

namespace OilGas.Operations.Tests;

public class AiTests
{
    private static (double[][] X, double[] Y) Linear(int n, int seed, double noise)
    {
        var rng = new Random(seed);
        var x = new double[n][]; var y = new double[n];
        for (int i = 0; i < n; i++)
        {
            x[i] = [rng.NextDouble() * 10, rng.NextDouble() * 5, rng.NextDouble()];
            y[i] = 3 + 2 * x[i][0] - 1.5 * x[i][1] + 0.5 * x[i][2] + noise * (rng.NextDouble() - 0.5);
        }
        return (x, y);
    }

    [Fact]
    public void LinearAndRidgeRegression()
    {
        var (x, y) = Linear(300, 1, 0.01);
        var lr = new LinearRegression();
        lr.Fit(x, y);
        Assert.Equal(3, lr.Intercept, 2);
        Assert.Equal(2, lr.Weights[0], 2);
        Assert.Equal(-1.5, lr.Weights[1], 2);
        var ridge = new LinearRegression(1000);
        ridge.Fit(x, y);
        Assert.True(Math.Abs(ridge.Weights[0]) < Math.Abs(lr.Weights[0]));
    }

    [Fact]
    public void LogisticRegressionAndMetrics()
    {
        var rng = new Random(2);
        var x = new double[400][]; var y = new int[400];
        for (int i = 0; i < 400; i++) { x[i] = [rng.NextDouble() * 4 - 2, rng.NextDouble() * 4 - 2]; y[i] = x[i][0] + x[i][1] > 0 ? 1 : 0; }
        var (xtr, ytr, xte, yte) = DataSplit.TrainTestSplit(x, y, 0.25);
        var m = new LogisticRegression();
        m.Fit(xtr, ytr);
        var rep = ClassificationReport.Create(yte, m.PredictMany(xte));
        Assert.True(rep.Accuracy > 0.93, $"acc {rep.Accuracy}");
        Assert.True(rep.F1 > 0.9);
        Assert.Equal(yte.Length, rep.ConfusionMatrix[0, 0] + rep.ConfusionMatrix[0, 1] + rep.ConfusionMatrix[1, 0] + rep.ConfusionMatrix[1, 1]);
        Assert.Equal(0.5, Metrics.F1([1, 1, 0, 0], [1, 0, 1, 0]), 9);
        Assert.Equal(Math.Sqrt(2.5), Metrics.Rmse([1, 2, 3, 4], [2, 4, 4, 2]), 9);
    }

    [Fact]
    public void KMeansSeparatesClusters()
    {
        var rng = new Random(3);
        var x = new List<double[]>();
        double[][] centers = [[0, 0], [10, 10], [0, 10]];
        foreach (var c in centers) for (int i = 0; i < 50; i++) x.Add([c[0] + rng.NextDouble(), c[1] + rng.NextDouble()]);
        var km = new KMeans(3);
        var labels = km.Fit([.. x]);
        Assert.Equal(3, labels.Distinct().Count());
        for (int g = 0; g < 3; g++) Assert.Single(labels.Skip(g * 50).Take(50).Distinct());
        Assert.True(km.Inertia < 50);
    }

    [Fact]
    public void TreesForestsAndBoosting()
    {
        var rng = new Random(4);
        int n = 600;
        var x = new double[n][]; var y = new double[n]; var yc = new int[n];
        for (int i = 0; i < n; i++)
        {
            x[i] = [rng.NextDouble() * 6, rng.NextDouble() * 6, rng.NextDouble()];
            y[i] = Math.Sin(x[i][0]) * 3 + (x[i][1] > 3 ? 2 : 0) + 0.1 * rng.NextDouble();
            yc[i] = (x[i][0] > 3 ? 1 : 0) + (x[i][1] > 3 ? 1 : 0);
        }
        var (xtr, ytr, xte, yte) = DataSplit.TrainTestSplit(x, y);
        var dt = new DecisionTreeRegressor(new TreeOptions { MaxDepth = 8 });
        dt.Fit(xtr, ytr);
        var rf = new RandomForestRegressor(new ForestOptions { Trees = 50 });
        rf.Fit(xtr, ytr);
        var gb = new GradientBoostingRegressor(150, 0.1, 3);
        gb.Fit(xtr, ytr);
        Assert.True(Metrics.R2(yte, dt.PredictMany(xte)) > 0.85);
        Assert.True(Metrics.R2(yte, rf.PredictMany(xte)) > 0.9);
        Assert.True(Metrics.R2(yte, gb.PredictMany(xte)) > 0.9);
        Assert.True(gb.TrainingLoss[^1] < gb.TrainingLoss[0]);
        Assert.True(rf.FeatureImportances[2] < 0.1); // noise feature

        var (ctr, cytr, cte, cyte) = DataSplit.TrainTestSplit(x, yc);
        var rfc = new RandomForestClassifier(new ForestOptions { Trees = 40 });
        rfc.Fit(ctr, cytr);
        Assert.Equal(3, rfc.ClassCount);
        Assert.True(Metrics.Accuracy(cyte, rfc.PredictMany(cte)) > 0.93);
        var dtc = new DecisionTreeClassifier();
        dtc.Fit(ctr, cytr);
        Assert.True(Metrics.Accuracy(cyte, dtc.PredictMany(cte)) > 0.93);
        Assert.Equal(1.0, rfc.PredictProba(cte[0]).Sum(), 9);
    }

    [Fact]
    public void AnomalyDetectors()
    {
        var rng = new Random(5);
        var z = new ZScoreDetector(50, 4);
        var ew = new EwmaDetector(0.2, 3, warmup: 50);
        int zFalse = 0, ewFalse = 0;
        for (int i = 0; i < 500; i++)
        {
            double v = 10 + rng.NextDouble() - 0.5;
            if (z.Update(v).IsAnomaly) zFalse++;
            if (ew.Update(v).IsAnomaly) ewFalse++;
        }
        Assert.True(z.Update(25).IsAnomaly);
        Assert.True(zFalse <= 2);
        Assert.True(ewFalse <= 10);
        bool shift = false;
        for (int i = 0; i < 30 && !shift; i++) shift = ew.Update(10.6 + rng.NextDouble() * 0.2 - 0.1).IsAnomaly; // small persistent shift
        Assert.True(shift);

        var x = new double[300][];
        for (int i = 0; i < 300; i++) x[i] = [rng.NextDouble(), rng.NextDouble()];
        var iso = new IsolationForest(100, 128, 0.02);
        iso.Fit(x);
        Assert.True(iso.Score([5, 5]) > iso.Score([0.5, 0.5]));
        Assert.True(iso.IsAnomaly([5, 5]));
        Assert.False(iso.IsAnomaly([0.5, 0.5]));
    }

    [Fact]
    public void ForecastingModels()
    {
        var trend = Enumerable.Range(0, 50).Select(i => 100 + 2.0 * i).ToArray();
        var holt = HoltLinear.FitOptimal(trend);
        Assert.Equal(200, holt.Forecast(1)[0], 1);

        var seasonal = Enumerable.Range(0, 48).Select(i => 50 + 0.5 * i + 10 * Math.Sin(2 * Math.PI * i / 12)).ToArray();
        var hw = HoltWinters.FitOptimal(seasonal, 12);
        var f = hw.Forecast(12);
        for (int h = 0; h < 12; h++)
        {
            int t = 48 + h;
            Assert.InRange(f[h] - (50 + 0.5 * t + 10 * Math.Sin(2 * Math.PI * t / 12)), -2.5, 2.5);
        }

        var rng = new Random(6);
        var ar = new double[4000]; ar[0] = 0; ar[1] = 0;
        for (int t = 2; t < ar.Length; t++) ar[t] = 0.6 * ar[t - 1] - 0.2 * ar[t - 2] + 0.1 * (rng.NextDouble() - 0.5);
        var m = new ArimaLite(2).Fit(ar);
        Assert.InRange(m.Coefficients[0], 0.52, 0.68);
        Assert.InRange(m.Coefficients[1], -0.28, -0.12);
        var lin = Enumerable.Range(0, 100).Select(i => 5.0 + 3 * i).ToArray();
        var d1 = new ArimaLite(1, 1).Fit(lin);
        Assert.Equal(5 + 3 * 102, d1.Forecast(3)[2], 6);

        var (lx, ly) = FeatureEngineering.LagMatrix(lin, 3);
        Assert.Equal(97, lx.Length);
        Assert.Equal([lin[2], lin[1], lin[0]], lx[0]);
        Assert.Equal(lin[3], ly[0]);
        Assert.Equal(2.5, FeatureEngineering.RollingMean([1, 2, 3], 2)[2], 9);
    }

    [Fact]
    public void ProductionForecasterRecoversDecline()
    {
        var (t, q) = SyntheticData.DeclineSeries(540, 1500, 0.003, 0.6, 0.03);
        var pf = new ProductionForecaster().Fit(t, q);
        Assert.InRange(pf.Decline!.Qi, 1350, 1650);
        Assert.InRange(pf.Decline.B, 0.3, 0.9);
        var fc = pf.Forecast(180);
        var truth = new ArpsParameters(1500, 0.003, 0.6);
        Assert.Equal(180, fc.Rate.Length);
        Assert.InRange(fc.Rate[^1] / truth.Rate(fc.TimeDays[^1]), 0.9, 1.1);
        Assert.True(fc.Low[^1] < fc.Rate[^1] && fc.Rate[^1] < fc.High[^1]);
        Assert.True(pf.Eur(50) > truth.Cumulative(540));
    }

    [Fact]
    public void DomainModelsTrainAndPredict()
    {
        var (ex, ey) = SyntheticData.EspConditions(1500, 11);
        var esp = new EquipmentFailurePredictor();
        esp.Train(ex.Take(1200).ToList(), ey.Take(1200).ToList());
        var rep = esp.Evaluate(ex.Skip(1200).ToList(), ey.Skip(1200).ToList());
        Assert.True(rep.Accuracy > 0.9, $"ESP acc {rep.Accuracy}");
        Assert.True(esp.FailureProbability(new EquipmentCondition(8, 60, 300, 700, 55)) > esp.FailureProbability(new EquipmentCondition(1.6, 45, 225, 1200, 55)));

        var rul = RemainingUsefulLife.Estimate([0, 10, 20, 30, 40], [1.0, 1.5, 2.0, 2.5, 3.0], 5.0);
        Assert.Equal(40, rul.RulHours, 6);
        Assert.True(double.IsPositiveInfinity(RemainingUsefulLife.Estimate([0, 1, 2], [3.0, 3.0, 2.9], 5).RulHours));

        var rop = RopOptimizer.TrainSynthetic(1200);
        var cur = new DrillingConditions(12, 80, 700, 8000, 10000, 10);
        var res = rop.Optimize(cur, (5, 50), (60, 220));
        Assert.True(res.PredictedRop > res.BaselineRop * 1.2, $"{res.PredictedRop} vs {res.BaselineRop}");
        Assert.InRange(res.Wob, 20, 45);
        Assert.True(SyntheticData.TrueRop(cur with { Wob = res.Wob, Rpm = res.Rpm }) > SyntheticData.TrueRop(cur));

        var (lx, lk) = SyntheticData.Logs(1500);
        var perm = new ReservoirPropertyPredictor();
        perm.Train(lx.Take(1200).ToList(), lk.Take(1200).ToList());
        Assert.True(perm.Evaluate(lx.Skip(1200).ToList(), lk.Skip(1200).ToList()).R2 > 0.8);
        Assert.True(perm.PredictPermeability(new LogSample(0.28, 25)) > perm.PredictPermeability(new LogSample(0.08, 110)));

        var (vx, vy) = SyntheticData.WellTests(800);
        var vfm = new VirtualFlowMeter();
        vfm.Train(vx.Take(650).ToList(), vy.Take(650).ToList());
        Assert.True(vfm.Evaluate(vx.Skip(650).ToList(), vy.Skip(650).ToList()).R2 > 0.95);
        var m = vx[700];
        double s = 0;
        for (int i = 0; i < 20; i++) s = vfm.Estimate(m);
        Assert.Equal(vfm.EstimateRaw(m), s, 0);
    }

    private sealed class FakeHandler(Func<HttpRequestMessage, string, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<string> Bodies { get; } = [];
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            Bodies.Add(body);
            Requests.Add(request);
            return respond(request, body);
        }
    }

    private static HttpResponseMessage Json(string s) => new(HttpStatusCode.OK) { Content = new StringContent(s, Encoding.UTF8, "application/json") };

    [Fact]
    public async Task CopilotExecutesToolCallsWithFakeHttp()
    {
        int call = 0;
        var handler = new FakeHandler((req, body) =>
        {
            call++;
            if (call == 1)
                return Json("""{"model":"test","choices":[{"finish_reason":"tool_calls","message":{"role":"assistant","content":null,"tool_calls":[{"id":"c1","type":"function","function":{"name":"arps_decline_forecast","arguments":"{\"qi\":1000,\"di\":0.001,\"b\":0,\"days\":365}"}}]}}]}""");
            return Json("""{"model":"test","choices":[{"finish_reason":"stop","message":{"role":"assistant","content":"Rate after 1 year ≈ 694 bbl/d."}}],"usage":{"prompt_tokens":50,"completion_tokens":10,"total_tokens":60}}""");
        });
        using var http = new HttpClient(handler);
        var options = new LlmOptions { BaseUrl = "https://llm.example.test/v1/", Model = "m1", ApiKey = "test-key" };
        var copilot = new OilGasCopilot(new OpenAiChatClient(options, http), CopilotTools.CreateDefault());
        string? toolResult = null;
        copilot.ToolInvoked += (_, r) => toolResult = r;
        var answer = await copilot.AskAsync("Forecast my well");
        Assert.Equal("Rate after 1 year ≈ 694 bbl/d.", answer);
        Assert.Equal(2, call);
        Assert.Equal("https://llm.example.test/v1/chat/completions", handler.Requests[0].RequestUri!.ToString());
        Assert.Equal("Bearer test-key", handler.Requests[0].Headers.Authorization!.ToString());
        using (var doc = JsonDocument.Parse(handler.Bodies[0]))
        {
            Assert.Equal("m1", doc.RootElement.GetProperty("model").GetString());
            Assert.Equal("system", doc.RootElement.GetProperty("messages")[0].GetProperty("role").GetString());
            Assert.Equal("arps_decline_forecast", doc.RootElement.GetProperty("tools")[0].GetProperty("function").GetProperty("name").GetString());
        }
        using (var doc = JsonDocument.Parse(toolResult!))
            Assert.Equal(1000 * Math.Exp(-0.365), doc.RootElement.GetProperty("rate_at_horizon").GetDouble(), 2);
        using (var doc = JsonDocument.Parse(handler.Bodies[1]))
        {
            var msgs = doc.RootElement.GetProperty("messages");
            Assert.Equal("tool", msgs[msgs.GetArrayLength() - 1].GetProperty("role").GetString());
            Assert.Equal("c1", msgs[msgs.GetArrayLength() - 1].GetProperty("tool_call_id").GetString());
        }
        Assert.Equal(60, copilot.LastUsage!.TotalTokens);
        Assert.Contains("error", new ToolRegistry().Invoke("missing", "{}"));
    }

    [Fact]
    public async Task StreamingAndHuggingFaceWithFakeHttp()
    {
        var sse = "data: {\"choices\":[{\"delta\":{\"content\":\"Hello\"}}]}\n\ndata: {\"choices\":[{\"delta\":{\"content\":\" field\"}}]}\n\ndata: [DONE]\n\n";
        var handler = new FakeHandler((req, body) =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("/chat/completions"))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(sse, Encoding.UTF8, "text/event-stream") };
            if (req.RequestUri.AbsolutePath.EndsWith("gpt2")) return Json("""[{"generated_text":" pressure"}]""");
            return Json("[[1.0, 2.0], [3.0, 4.0]]");
        });
        using var http = new HttpClient(handler);
        var copilot = new OilGasCopilot(new OpenAiChatClient(new LlmOptions { BaseUrl = "http://localhost/v1" }, http));
        var sb = new StringBuilder();
        await foreach (var d in copilot.AskStreamingAsync("hi")) sb.Append(d);
        Assert.Equal("Hello field", sb.ToString());
        Assert.Equal("Hello field", copilot.History[^1].Content);
        Assert.Contains("\"stream\":true", handler.Bodies[0]);

        using var hf = new HuggingFaceClient("hf-test", http, "https://hf.example.test/models");
        Assert.Equal(" pressure", await hf.TextGenerationAsync("gpt2", "Reservoir"));
        var emb = await hf.FeatureExtractionAsync("bge", "porosity");
        Assert.Equal(new[] { 2f, 3f }, emb);
        Assert.Equal("Bearer hf-test", handler.Requests[^1].Headers.Authorization!.ToString());
    }
}
