using OilGas.Numerics;

namespace OilGas.Production;

/// <summary>Inflow performance relationship (IPR): rate as a function of bottomhole flowing pressure.</summary>
public interface IInflowModel
{
    /// <summary>Average reservoir pressure, psia.</summary>
    double ReservoirPressurePsia { get; }

    /// <summary>Absolute open flow (rate at pwf = 0).</summary>
    double AbsoluteOpenFlow { get; }

    /// <summary>Rate (STB/d for oil models, Mscf/d for gas models) at a flowing bottomhole pressure.</summary>
    double Rate(double flowingPressurePsia);

    /// <summary>Flowing bottomhole pressure (psia) required for a rate (inverse IPR).</summary>
    double FlowingPressure(double rate);
}

/// <summary>A point on an IPR curve.</summary>
public readonly record struct InflowPoint(double FlowingPressurePsia, double Rate);

/// <summary>IPR helpers.</summary>
public static class InflowExtensions
{
    /// <summary>Samples the IPR curve from pwf = Pr down to 0.</summary>
    public static InflowPoint[] Curve(this IInflowModel model, int points = 30)
    {
        var res = new InflowPoint[points];
        for (int i = 0; i < points; i++)
        {
            double pwf = model.ReservoirPressurePsia * (1 - (double)i / (points - 1));
            res[i] = new InflowPoint(pwf, model.Rate(pwf));
        }
        return res;
    }
}

/// <summary>Straight-line productivity-index IPR: q = J·(Pr − pwf) (undersaturated oil, Darcy flow).</summary>
/// <param name="ReservoirPressurePsia">Reservoir pressure, psia.</param>
/// <param name="ProductivityIndex">Productivity index J, STB/d/psi.</param>
public sealed record ProductivityIndexIpr(double ReservoirPressurePsia, double ProductivityIndex) : IInflowModel
{
    /// <summary>Builds the IPR from a single well test.</summary>
    public static ProductivityIndexIpr FromTest(double reservoirPressurePsia, double testRate, double testPwfPsia) =>
        new(reservoirPressurePsia, testRate / (reservoirPressurePsia - testPwfPsia));

    /// <summary>Darcy radial-flow PI: J = kh/(141.2·Bo·μo·[ln(re/rw) − 0.75 + s]).</summary>
    public static ProductivityIndexIpr FromReservoir(double reservoirPressurePsia, double permeabilityMd, double thicknessFt,
        double oilFvfRbStb, double viscosityCp, double drainageRadiusFt, double wellboreRadiusFt, double skin = 0) =>
        new(reservoirPressurePsia, permeabilityMd * thicknessFt /
            (141.2 * oilFvfRbStb * viscosityCp * (Math.Log(drainageRadiusFt / wellboreRadiusFt) - 0.75 + skin)));

    /// <inheritdoc />
    public double AbsoluteOpenFlow => ProductivityIndex * ReservoirPressurePsia;
    /// <inheritdoc />
    public double Rate(double flowingPressurePsia) => Math.Max(0, ProductivityIndex * (ReservoirPressurePsia - flowingPressurePsia));
    /// <inheritdoc />
    public double FlowingPressure(double rate) => ReservoirPressurePsia - rate / ProductivityIndex;
}

/// <summary>Vogel (1968) IPR for solution-gas-drive (saturated) reservoirs: q/qmax = 1 − 0.2(pwf/Pr) − 0.8(pwf/Pr)².</summary>
/// <param name="ReservoirPressurePsia">Reservoir pressure, psia.</param>
/// <param name="MaxRate">Absolute open flow qmax, STB/d.</param>
public sealed record VogelIpr(double ReservoirPressurePsia, double MaxRate) : IInflowModel
{
    /// <summary>Builds the IPR from a single test point.</summary>
    public static VogelIpr FromTest(double reservoirPressurePsia, double testRate, double testPwfPsia)
    {
        double x = testPwfPsia / reservoirPressurePsia;
        return new VogelIpr(reservoirPressurePsia, testRate / (1 - 0.2 * x - 0.8 * x * x));
    }

    /// <inheritdoc />
    public double AbsoluteOpenFlow => MaxRate;
    /// <inheritdoc />
    public double Rate(double flowingPressurePsia)
    {
        double x = Math.Clamp(flowingPressurePsia / ReservoirPressurePsia, 0, 1);
        return MaxRate * (1 - 0.2 * x - 0.8 * x * x);
    }
    /// <inheritdoc />
    public double FlowingPressure(double rate)
    {
        double r = Math.Clamp(rate / MaxRate, 0, 1);
        return ReservoirPressurePsia * (-0.2 + Math.Sqrt(0.04 + 3.2 * (1 - r))) / 1.6;
    }
}

/// <summary>
/// Composite (generalized Vogel) IPR: linear above the bubble point, Vogel below:
/// q = qb + (J·Pb/1.8)[1 − 0.2(pwf/Pb) − 0.8(pwf/Pb)²] for pwf &lt; Pb.
/// </summary>
/// <param name="ReservoirPressurePsia">Reservoir pressure, psia (≥ Pb).</param>
/// <param name="BubblePointPsia">Bubble-point pressure, psia.</param>
/// <param name="ProductivityIndex">Productivity index above Pb, STB/d/psi.</param>
public sealed record CompositeVogelIpr(double ReservoirPressurePsia, double BubblePointPsia, double ProductivityIndex) : IInflowModel
{
    /// <summary>Builds the IPR from one test point (above or below Pb).</summary>
    public static CompositeVogelIpr FromTest(double reservoirPressurePsia, double bubblePointPsia, double testRate, double testPwfPsia)
    {
        double pb = Math.Min(bubblePointPsia, reservoirPressurePsia);
        double j;
        if (testPwfPsia >= pb) j = testRate / (reservoirPressurePsia - testPwfPsia);
        else
        {
            double x = testPwfPsia / pb;
            j = testRate / (reservoirPressurePsia - pb + pb / 1.8 * (1 - 0.2 * x - 0.8 * x * x));
        }
        return new CompositeVogelIpr(reservoirPressurePsia, pb, j);
    }

    private double Pb => Math.Min(BubblePointPsia, ReservoirPressurePsia);

    /// <summary>Rate at the bubble point qb = J(Pr − Pb).</summary>
    public double BubblePointRate => ProductivityIndex * (ReservoirPressurePsia - Pb);

    /// <inheritdoc />
    public double AbsoluteOpenFlow => BubblePointRate + ProductivityIndex * Pb / 1.8;

    /// <inheritdoc />
    public double Rate(double flowingPressurePsia)
    {
        double pwf = Math.Max(0, flowingPressurePsia);
        if (pwf >= Pb) return Math.Max(0, ProductivityIndex * (ReservoirPressurePsia - pwf));
        double x = pwf / Pb;
        return BubblePointRate + ProductivityIndex * Pb / 1.8 * (1 - 0.2 * x - 0.8 * x * x);
    }

    /// <inheritdoc />
    public double FlowingPressure(double rate)
    {
        if (rate <= BubblePointRate) return ReservoirPressurePsia - rate / ProductivityIndex;
        double qv = ProductivityIndex * Pb / 1.8;
        double r = Math.Clamp((rate - BubblePointRate) / qv, 0, 1);
        return Pb * (-0.2 + Math.Sqrt(0.04 + 3.2 * (1 - r))) / 1.6;
    }
}

/// <summary>Fetkovich (1973) oil-well IPR: q = C·(Pr² − pwf²)^n (rate in STB/d).</summary>
/// <param name="ReservoirPressurePsia">Reservoir pressure, psia.</param>
/// <param name="C">Flow coefficient, STB/d/psi^(2n).</param>
/// <param name="N">Deliverability exponent (0.5–1.0).</param>
public sealed record FetkovichIpr(double ReservoirPressurePsia, double C, double N) : IInflowModel
{
    /// <summary>Fits C and n to multi-rate test data by log-log regression of q vs (Pr² − pwf²).</summary>
    public static FetkovichIpr FromTests(double reservoirPressurePsia, ReadOnlySpan<double> rates, ReadOnlySpan<double> flowingPressuresPsia)
    {
        var (c, n) = BackpressureFit.Fit(reservoirPressurePsia, rates, flowingPressuresPsia);
        return new FetkovichIpr(reservoirPressurePsia, c, n);
    }

    /// <inheritdoc />
    public double AbsoluteOpenFlow => Rate(0);
    /// <inheritdoc />
    public double Rate(double flowingPressurePsia)
    {
        double d = ReservoirPressurePsia * ReservoirPressurePsia - flowingPressurePsia * flowingPressurePsia;
        return d <= 0 ? 0 : C * Math.Pow(d, N);
    }
    /// <inheritdoc />
    public double FlowingPressure(double rate) =>
        Math.Sqrt(Math.Max(0, ReservoirPressurePsia * ReservoirPressurePsia - Math.Pow(Math.Max(rate, 0) / C, 1 / N)));
}

/// <summary>
/// Gas-well backpressure (Rawlins-Schellhardt 1936) deliverability: q = C·(Pr² − pwf²)^n, rate in Mscf/d.
/// </summary>
/// <param name="ReservoirPressurePsia">Reservoir pressure, psia.</param>
/// <param name="C">Performance coefficient, Mscf/d/psi^(2n).</param>
/// <param name="N">Exponent (0.5 turbulent – 1.0 laminar).</param>
public sealed record GasBackpressureIpr(double ReservoirPressurePsia, double C, double N) : IInflowModel
{
    /// <summary>Fits C and n from multipoint (flow-after-flow / isochronal) test data.</summary>
    public static GasBackpressureIpr FromTests(double reservoirPressurePsia, ReadOnlySpan<double> ratesMscfD, ReadOnlySpan<double> flowingPressuresPsia)
    {
        var (c, n) = BackpressureFit.Fit(reservoirPressurePsia, ratesMscfD, flowingPressuresPsia);
        return new GasBackpressureIpr(reservoirPressurePsia, c, n);
    }

    /// <inheritdoc />
    public double AbsoluteOpenFlow => Rate(14.696);
    /// <inheritdoc />
    public double Rate(double flowingPressurePsia)
    {
        double d = ReservoirPressurePsia * ReservoirPressurePsia - flowingPressurePsia * flowingPressurePsia;
        return d <= 0 ? 0 : C * Math.Pow(d, N);
    }
    /// <inheritdoc />
    public double FlowingPressure(double rate) =>
        Math.Sqrt(Math.Max(0, ReservoirPressurePsia * ReservoirPressurePsia - Math.Pow(Math.Max(rate, 0) / C, 1 / N)));
}

/// <summary>
/// Jones, Blount &amp; Glaze (1976) laminar + turbulent IPR. Gas: Pr² − pwf² = A·q + B·q² (q in Mscf/d);
/// oil: Pr − pwf = A·q + B·q² (q in STB/d).
/// </summary>
/// <param name="ReservoirPressurePsia">Reservoir pressure, psia.</param>
/// <param name="A">Laminar (Darcy) coefficient.</param>
/// <param name="B">Turbulence (non-Darcy) coefficient.</param>
/// <param name="IsGas">True for the pressure-squared gas form.</param>
public sealed record JonesIpr(double ReservoirPressurePsia, double A, double B, bool IsGas = true) : IInflowModel
{
    /// <summary>Fits A (intercept) and B (slope) by linear regression of Δp/q (or Δp²/q) vs q.</summary>
    public static JonesIpr FromTests(double reservoirPressurePsia, ReadOnlySpan<double> rates, ReadOnlySpan<double> flowingPressuresPsia, bool isGas = true)
    {
        var y = new double[rates.Length];
        for (int i = 0; i < rates.Length; i++)
        {
            double d = isGas ? reservoirPressurePsia * reservoirPressurePsia - flowingPressuresPsia[i] * flowingPressuresPsia[i]
                             : reservoirPressurePsia - flowingPressuresPsia[i];
            y[i] = d / rates[i];
        }
        var fit = Stats.LinearRegression(rates, y);
        return new JonesIpr(reservoirPressurePsia, fit.Intercept, Math.Max(0, fit.Slope), isGas);
    }

    private double Drawdown(double pwf) => IsGas ? ReservoirPressurePsia * ReservoirPressurePsia - pwf * pwf : ReservoirPressurePsia - pwf;

    /// <inheritdoc />
    public double AbsoluteOpenFlow => Rate(IsGas ? 14.696 : 0);
    /// <inheritdoc />
    public double Rate(double flowingPressurePsia)
    {
        double d = Drawdown(flowingPressurePsia);
        if (d <= 0) return 0;
        return B <= 1e-300 ? d / A : (-A + Math.Sqrt(A * A + 4 * B * d)) / (2 * B);
    }
    /// <inheritdoc />
    public double FlowingPressure(double rate)
    {
        double d = A * rate + B * rate * rate;
        return IsGas ? Math.Sqrt(Math.Max(0, ReservoirPressurePsia * ReservoirPressurePsia - d)) : ReservoirPressurePsia - d;
    }
}

internal static class BackpressureFit
{
    public static (double C, double N) Fit(double pr, ReadOnlySpan<double> q, ReadOnlySpan<double> pwf)
    {
        if (q.Length < 2) throw new ArgumentException("At least two test points are required.");
        var lx = new double[q.Length]; var ly = new double[q.Length];
        for (int i = 0; i < q.Length; i++)
        {
            lx[i] = Math.Log10(pr * pr - pwf[i] * pwf[i]);
            ly[i] = Math.Log10(q[i]);
        }
        var fit = Stats.LinearRegression(lx, ly);
        return (Math.Pow(10, fit.Intercept), fit.Slope);
    }
}
