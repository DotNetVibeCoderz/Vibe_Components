namespace OilGas.Numerics;

/// <summary>
/// Linear Kalman filter: x' = F x + w, z = H x + v. Used for sensor smoothing (SCADA),
/// virtual flow metering and state estimation in digital twins.
/// </summary>
public sealed class KalmanFilter
{
    public KalmanFilter(Matrix f, Matrix h, Matrix q, Matrix r, double[] x0, Matrix p0)
    {
        F = f; H = h; Q = q; R = r; X = (double[])x0.Clone(); P = p0.Clone();
    }

    public Matrix F { get; }
    public Matrix H { get; }
    public Matrix Q { get; }
    public Matrix R { get; }
    public double[] X { get; private set; }
    public Matrix P { get; private set; }

    public void Predict()
    {
        X = F.Multiply(X);
        P = F * P * F.Transpose() + Q;
    }

    public void Update(ReadOnlySpan<double> z)
    {
        var hx = H.Multiply(X);
        var y = new double[z.Length];
        for (int i = 0; i < z.Length; i++) y[i] = z[i] - hx[i];
        var ht = H.Transpose();
        var s = H * P * ht + R;
        var k = P * ht * s.Inverse();
        var ky = k.Multiply(y);
        for (int i = 0; i < X.Length; i++) X[i] += ky[i];
        P = (Matrix.Identity(X.Length) - k * H) * P;
    }

    /// <summary>Constant-velocity tracker for a single noisy scalar signal (state = [value, rate]).</summary>
    public static KalmanFilter ConstantVelocity(double dt, double processNoise, double measurementNoise, double initial = 0)
    {
        var f = new Matrix(new double[,] { { 1, dt }, { 0, 1 } });
        var h = new Matrix(new double[,] { { 1, 0 } });
        double q = processNoise;
        var qm = new Matrix(new double[,] { { q * dt * dt * dt / 3, q * dt * dt / 2 }, { q * dt * dt / 2, q * dt } });
        var r = new Matrix(new double[,] { { measurementNoise } });
        return new KalmanFilter(f, h, qm, r, [initial, 0], Matrix.Identity(2));
    }

    /// <summary>Filter a whole scalar signal with a constant-velocity model.</summary>
    public static double[] Smooth(ReadOnlySpan<double> signal, double processNoise = 1e-3, double measurementNoise = 1)
    {
        var kf = ConstantVelocity(1, processNoise, measurementNoise, signal.Length > 0 ? signal[0] : 0);
        var result = new double[signal.Length];
        Span<double> z = stackalloc double[1];
        for (int i = 0; i < signal.Length; i++)
        {
            kf.Predict();
            z[0] = signal[i];
            kf.Update(z);
            result[i] = kf.X[0];
        }
        return result;
    }
}
