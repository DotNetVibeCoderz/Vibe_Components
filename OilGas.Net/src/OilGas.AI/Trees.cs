namespace OilGas.AI;

/// <summary>Hyper-parameters for CART trees.</summary>
public sealed record TreeOptions
{
    public int MaxDepth { get; init; } = 12;
    public int MinSamplesSplit { get; init; } = 2;
    public int MinSamplesLeaf { get; init; } = 1;
    /// <summary>Features considered per split (0 = all). Random forests use √d (classification) or d/3 (regression).</summary>
    public int MaxFeatures { get; init; }
}

/// <summary>Array-based CART tree (regression: variance reduction; classification: Gini).</summary>
internal sealed class CartTree
{
    private readonly TreeOptions _o;
    private readonly Random _rng;
    private readonly bool _cls;
    private readonly int _classes;
    private readonly List<int> _feature = [], _left = [], _right = [];
    private readonly List<double> _threshold = [], _value = [];
    private readonly List<double[]?> _proba = [];
    private double[][] _x = [];
    private double[]? _y;
    private int[]? _yc;
    private double[] _keys = [];
    private int[] _items = [];
    private int[] _featIdx = [];

    public CartTree(TreeOptions options, Random rng, int classes = 0)
    {
        _o = options; _rng = rng; _classes = classes; _cls = classes > 0;
    }

    public double[] Importance { get; private set; } = [];
    public int NodeCount => _feature.Count;

    public void Build(double[][] x, double[]? y, int[]? yc, int[] indices)
    {
        _x = x; _y = y; _yc = yc;
        int d = x[0].Length;
        Importance = new double[d];
        _keys = new double[indices.Length];
        _items = new int[indices.Length];
        _featIdx = new int[d];
        for (int i = 0; i < d; i++) _featIdx[i] = i;
        var idx = (int[])indices.Clone();
        Grow(idx, 0, idx.Length, 0);
        _x = []; _keys = []; _items = [];
    }

    private int NewNode()
    {
        _feature.Add(-1); _left.Add(-1); _right.Add(-1); _threshold.Add(0); _value.Add(0); _proba.Add(null);
        return _feature.Count - 1;
    }

    private int Grow(int[] idx, int start, int end, int depth)
    {
        int node = NewNode();
        int n = end - start;
        double sum = 0, sumSq = 0;
        double[]? counts = null;
        if (_cls)
        {
            counts = new double[_classes];
            for (int i = start; i < end; i++) counts[_yc![idx[i]]]++;
            var p = new double[_classes];
            for (int c = 0; c < _classes; c++) p[c] = counts[c] / n;
            _proba[node] = p;
        }
        else
        {
            for (int i = start; i < end; i++) { double v = _y![idx[i]]; sum += v; sumSq += v * v; }
            _value[node] = sum / n;
        }

        bool pure = _cls ? Array.Exists(counts!, c => c == n) : sumSq - sum * sum / n <= 1e-12;
        if (depth >= _o.MaxDepth || n < _o.MinSamplesSplit || n < 2 * _o.MinSamplesLeaf || pure) return node;

        int d = _featIdx.Length;
        int mf = _o.MaxFeatures > 0 && _o.MaxFeatures < d ? _o.MaxFeatures : d;
        if (mf < d) for (int i = 0; i < mf; i++) { int j = i + _rng.Next(d - i); (_featIdx[i], _featIdx[j]) = (_featIdx[j], _featIdx[i]); }

        int bestF = -1; double bestT = 0, bestGain = 1e-12;
        double parentSq = 0;
        if (_cls) foreach (var c in counts!) parentSq += c * c;
        var cl = _cls ? new double[_classes] : null;
        var cr = _cls ? new double[_classes] : null;
        int minLeaf = Math.Max(1, _o.MinSamplesLeaf);

        for (int fi = 0; fi < mf; fi++)
        {
            int f = _featIdx[fi];
            for (int i = 0; i < n; i++) { _items[i] = idx[start + i]; _keys[i] = _x[_items[i]][f]; }
            Array.Sort(_keys, _items, 0, n);
            if (_keys[0] == _keys[n - 1]) continue;
            if (_cls)
            {
                Array.Clear(cl!); Array.Copy(counts!, cr!, _classes);
                double sqL = 0, sqR = parentSq;
                double parentImp = n - parentSq / n;
                for (int i = 0; i < n - 1; i++)
                {
                    int c = _yc![_items[i]];
                    sqL += 2 * cl![c] + 1; cl[c]++;
                    sqR -= 2 * cr![c] - 1; cr[c]--;
                    int nl = i + 1, nr = n - nl;
                    if (nl < minLeaf || nr < minLeaf || _keys[i] == _keys[i + 1]) continue;
                    double imp = nl - sqL / nl + nr - sqR / nr;
                    double gain = parentImp - imp;
                    if (gain > bestGain) { bestGain = gain; bestF = f; bestT = 0.5 * (_keys[i] + _keys[i + 1]); }
                }
            }
            else
            {
                double sl = 0, baseScore = sum * sum / n;
                for (int i = 0; i < n - 1; i++)
                {
                    sl += _y![_items[i]];
                    int nl = i + 1, nr = n - nl;
                    if (nl < minLeaf || nr < minLeaf || _keys[i] == _keys[i + 1]) continue;
                    double sr = sum - sl;
                    double gain = sl * sl / nl + sr * sr / nr - baseScore;
                    if (gain > bestGain) { bestGain = gain; bestF = f; bestT = 0.5 * (_keys[i] + _keys[i + 1]); }
                }
            }
        }
        if (bestF < 0) return node;

        // partition in place
        int lo = start, hi = end - 1;
        while (lo <= hi)
        {
            if (_x[idx[lo]][bestF] <= bestT) lo++;
            else { (idx[lo], idx[hi]) = (idx[hi], idx[lo]); hi--; }
        }
        if (lo == start || lo == end) return node;
        Importance[bestF] += bestGain;
        _feature[node] = bestF;
        _threshold[node] = bestT;
        int l = Grow(idx, start, lo, depth + 1);
        int r = Grow(idx, lo, end, depth + 1);
        _left[node] = l; _right[node] = r;
        return node;
    }

    public int Leaf(ReadOnlySpan<double> x)
    {
        int node = 0;
        while (_feature[node] >= 0) node = x[_feature[node]] <= _threshold[node] ? _left[node] : _right[node];
        return node;
    }

    public double PredictValue(ReadOnlySpan<double> x) => _value[Leaf(x)];
    public double[] PredictProba(ReadOnlySpan<double> x) => _proba[Leaf(x)]!;
}

internal static class TreeHelpers
{
    public static int[] AllIndices(int n) { var a = new int[n]; for (int i = 0; i < n; i++) a[i] = i; return a; }

    public static int Classes(int[] y) { int m = 0; foreach (var v in y) { if (v < 0) throw new ArgumentException("Labels must be ≥ 0."); m = Math.Max(m, v); } return m + 1; }

    public static double[] Normalize(double[] imp)
    {
        double s = 0; foreach (var v in imp) s += v;
        if (s > 0) for (int i = 0; i < imp.Length; i++) imp[i] /= s;
        return imp;
    }

    public static int ArgMax(ReadOnlySpan<double> p) { int b = 0; for (int i = 1; i < p.Length; i++) if (p[i] > p[b]) b = i; return b; }
}

/// <summary>CART regression tree.</summary>
public sealed class DecisionTreeRegressor(TreeOptions? options = null, int seed = 42) : IRegressor
{
    private CartTree? _tree;
    public TreeOptions Options { get; } = options ?? new TreeOptions();
    public double[] FeatureImportances { get; private set; } = [];

    public void Fit(double[][] x, double[] y)
    {
        _tree = new CartTree(Options, new Random(seed));
        _tree.Build(x, y, null, TreeHelpers.AllIndices(x.Length));
        FeatureImportances = TreeHelpers.Normalize(_tree.Importance);
    }

    public double Predict(ReadOnlySpan<double> x) => (_tree ?? throw new InvalidOperationException("Model not fitted.")).PredictValue(x);
}

/// <summary>CART classification tree (Gini).</summary>
public sealed class DecisionTreeClassifier(TreeOptions? options = null, int seed = 42) : IClassifier
{
    private CartTree? _tree;
    public TreeOptions Options { get; } = options ?? new TreeOptions();
    public int ClassCount { get; private set; }
    public double[] FeatureImportances { get; private set; } = [];

    public void Fit(double[][] x, int[] y)
    {
        ClassCount = TreeHelpers.Classes(y);
        _tree = new CartTree(Options, new Random(seed), ClassCount);
        _tree.Build(x, null, y, TreeHelpers.AllIndices(x.Length));
        FeatureImportances = TreeHelpers.Normalize(_tree.Importance);
    }

    public double[] PredictProba(ReadOnlySpan<double> x) => (double[])(_tree ?? throw new InvalidOperationException("Model not fitted.")).PredictProba(x).Clone();
    public int Predict(ReadOnlySpan<double> x) => TreeHelpers.ArgMax(_tree!.PredictProba(x));
}

/// <summary>Random forest options.</summary>
public sealed record ForestOptions
{
    public int Trees { get; init; } = 100;
    public int MaxDepth { get; init; } = 14;
    public int MinSamplesLeaf { get; init; } = 1;
    /// <summary>Features per split (0 = default: √d classification, max(1, d/3) regression).</summary>
    public int MaxFeatures { get; init; }
    /// <summary>Bootstrap sample fraction.</summary>
    public double SampleFraction { get; init; } = 1.0;
    public int Seed { get; init; } = 42;
}

/// <summary>Random forest regressor (bagged CART, parallel training).</summary>
public sealed class RandomForestRegressor(ForestOptions? options = null) : IRegressor
{
    private CartTree[] _trees = [];
    public ForestOptions Options { get; } = options ?? new ForestOptions();
    public double[] FeatureImportances { get; private set; } = [];

    public void Fit(double[][] x, double[] y)
    {
        int d = x[0].Length, n = x.Length;
        var to = new TreeOptions { MaxDepth = Options.MaxDepth, MinSamplesLeaf = Options.MinSamplesLeaf, MaxFeatures = Options.MaxFeatures > 0 ? Options.MaxFeatures : Math.Max(1, d / 3) };
        var trees = new CartTree[Options.Trees];
        int m = Math.Max(2, (int)(n * Options.SampleFraction));
        Parallel.For(0, Options.Trees, t =>
        {
            var rng = new Random(Options.Seed + 7919 * t);
            var idx = new int[m];
            for (int i = 0; i < m; i++) idx[i] = rng.Next(n);
            var tree = new CartTree(to, rng);
            tree.Build(x, y, null, idx);
            trees[t] = tree;
        });
        _trees = trees;
        var imp = new double[d];
        foreach (var t in trees) { var ti = TreeHelpers.Normalize(t.Importance); for (int j = 0; j < d; j++) imp[j] += ti[j]; }
        FeatureImportances = TreeHelpers.Normalize(imp);
    }

    public double Predict(ReadOnlySpan<double> x)
    {
        if (_trees.Length == 0) throw new InvalidOperationException("Model not fitted.");
        double s = 0;
        foreach (var t in _trees) s += t.PredictValue(x);
        return s / _trees.Length;
    }

    /// <summary>Mean and standard deviation across trees (a cheap uncertainty estimate).</summary>
    public (double Mean, double StdDev) PredictWithUncertainty(ReadOnlySpan<double> x)
    {
        double s = 0, sq = 0;
        foreach (var t in _trees) { double v = t.PredictValue(x); s += v; sq += v * v; }
        double m = s / _trees.Length;
        return (m, Math.Sqrt(Math.Max(0, sq / _trees.Length - m * m)));
    }
}

/// <summary>Random forest classifier (probability averaging).</summary>
public sealed class RandomForestClassifier(ForestOptions? options = null) : IClassifier
{
    private CartTree[] _trees = [];
    public ForestOptions Options { get; } = options ?? new ForestOptions();
    public int ClassCount { get; private set; }
    public double[] FeatureImportances { get; private set; } = [];

    public void Fit(double[][] x, int[] y)
    {
        int d = x[0].Length, n = x.Length;
        ClassCount = TreeHelpers.Classes(y);
        var to = new TreeOptions { MaxDepth = Options.MaxDepth, MinSamplesLeaf = Options.MinSamplesLeaf, MaxFeatures = Options.MaxFeatures > 0 ? Options.MaxFeatures : Math.Max(1, (int)Math.Round(Math.Sqrt(d))) };
        var trees = new CartTree[Options.Trees];
        int m = Math.Max(2, (int)(n * Options.SampleFraction));
        int k = ClassCount;
        Parallel.For(0, Options.Trees, t =>
        {
            var rng = new Random(Options.Seed + 7919 * t);
            var idx = new int[m];
            for (int i = 0; i < m; i++) idx[i] = rng.Next(n);
            var tree = new CartTree(to, rng, k);
            tree.Build(x, null, y, idx);
            trees[t] = tree;
        });
        _trees = trees;
        var imp = new double[d];
        foreach (var t in trees) { var ti = TreeHelpers.Normalize(t.Importance); for (int j = 0; j < d; j++) imp[j] += ti[j]; }
        FeatureImportances = TreeHelpers.Normalize(imp);
    }

    public double[] PredictProba(ReadOnlySpan<double> x)
    {
        if (_trees.Length == 0) throw new InvalidOperationException("Model not fitted.");
        var p = new double[ClassCount];
        foreach (var t in _trees) { var tp = t.PredictProba(x); for (int c = 0; c < tp.Length; c++) p[c] += tp[c]; }
        for (int c = 0; c < p.Length; c++) p[c] /= _trees.Length;
        return p;
    }

    public int Predict(ReadOnlySpan<double> x) => TreeHelpers.ArgMax(PredictProba(x));
}

/// <summary>Gradient-boosted regression trees (squared loss, shrinkage, stochastic subsampling).</summary>
public sealed class GradientBoostingRegressor(int estimators = 200, double learningRate = 0.1, int maxDepth = 3, double subsample = 0.8, int seed = 42) : IRegressor
{
    private readonly List<CartTree> _trees = [];
    private double _f0;
    public int Estimators { get; } = estimators;
    public double LearningRate { get; } = learningRate;
    /// <summary>Training RMSE after each stage.</summary>
    public List<double> TrainingLoss { get; } = [];

    public void Fit(double[][] x, double[] y)
    {
        _trees.Clear(); TrainingLoss.Clear();
        int n = x.Length;
        _f0 = 0; foreach (var v in y) _f0 += v; _f0 /= n;
        var f = new double[n];
        Array.Fill(f, _f0);
        var resid = new double[n];
        var rng = new Random(seed);
        var opts = new TreeOptions { MaxDepth = maxDepth, MinSamplesLeaf = 2 };
        int m = Math.Max(2, (int)(n * Math.Clamp(subsample, 0.1, 1)));
        var all = TreeHelpers.AllIndices(n);
        for (int s = 0; s < Estimators; s++)
        {
            for (int i = 0; i < n; i++) resid[i] = y[i] - f[i];
            int[] idx;
            if (m < n)
            {
                for (int i = n - 1; i > 0; i--) { int j = rng.Next(i + 1); (all[i], all[j]) = (all[j], all[i]); }
                idx = all[..m];
            }
            else idx = all;
            var tree = new CartTree(opts, rng);
            tree.Build(x, resid, null, idx);
            _trees.Add(tree);
            double loss = 0;
            for (int i = 0; i < n; i++) { f[i] += LearningRate * tree.PredictValue(x[i]); loss += (y[i] - f[i]) * (y[i] - f[i]); }
            TrainingLoss.Add(Math.Sqrt(loss / n));
        }
    }

    public double Predict(ReadOnlySpan<double> x)
    {
        double s = _f0;
        foreach (var t in _trees) s += LearningRate * t.PredictValue(x);
        return s;
    }
}
