namespace ElevedBench.Core;

public enum Metric
{
    Max, P99, P95, Average, Median, P5, P1, P0dot2, P0dot1,
    Low1Average, Low0dot2Average, Low0dot1Average,
    Low1Integral, Low0dot2Integral, Low0dot1Integral,
    Min, AdaptiveStd
}

public readonly record struct Smoothness(
    double SmoothPercent, double LowFpsPercent, double StutterPercent,
    double SmoothSeconds, double LowFpsSeconds, double StutterSeconds);

/// <summary>
/// Port of CapFrameX 1.9.1 FrametimeStatisticProvider (MIT, DevTechProfile).
/// The order of every floating point operation is kept on purpose: results are bit-identical.
/// </summary>
public sealed class FrameStats
{
    public const int RoundingDigits = 1;          // CapFrameX FpsValuesRoundingDigits
    public const double AverageWindowMs = 500;    // CapFrameX IntervalAverageWindowTime
    public const double StutteringFactor = 2.5;   // CapFrameX StutteringFactor
    public const double LowFpsThreshold = 25.0;   // CapFrameX StutteringThreshold

    private readonly IList<double> _ft;
    private readonly double[] _ftSorted;
    private readonly double[] _fps;
    private readonly double[] _fpsSorted;
    private readonly double _sum;

    public int Count => _ft.Count;

    public FrameStats(IList<double> frametimes)
    {
        _ft = frametimes;
        _ftSorted = frametimes.ToArray();
        Array.Sort(_ftSorted);
        _fps = new double[frametimes.Count];
        for (int i = 0; i < _fps.Length; i++) _fps[i] = 1000.0 / frametimes[i];
        _fpsSorted = (double[])_fps.Clone();
        Array.Sort(_fpsSorted);
        _sum = frametimes.Sum();
    }

    /// <summary>Value shown in FPS, rounded like the original.</summary>
    public double Fps(Metric metric)
    {
        if (Count == 0) return double.NaN;
        double value = metric switch
        {
            Metric.Max => _fpsSorted[^1],
            Metric.P99 => Quantile(_fpsSorted, 0.99),
            Metric.P95 => Quantile(_fpsSorted, 0.95),
            Metric.Average => (double)((long)Count * 1000) / _sum,
            Metric.Median => Quantile(_fpsSorted, 0.5),
            Metric.P5 => Quantile(_fpsSorted, 0.05),
            Metric.P1 => Quantile(_fpsSorted, 0.01),
            Metric.P0dot2 => Quantile(_fpsSorted, 0.002),
            Metric.P0dot1 => Quantile(_fpsSorted, 0.001),
            Metric.Low1Average => 1000.0 / HighAverage(0.99),
            Metric.Low0dot2Average => 1000.0 / HighAverage(0.998),
            Metric.Low0dot1Average => 1000.0 / HighAverage(0.999),
            Metric.Low1Integral => 1000.0 / HighIntegral(0.99),
            Metric.Low0dot2Integral => 1000.0 / HighIntegral(0.998),
            Metric.Low0dot1Integral => 1000.0 / HighIntegral(0.999),
            Metric.Min => _fpsSorted[0],
            Metric.AdaptiveStd => FpsAdaptiveStd(),
            _ => double.NaN
        };
        return Round(value);
    }

    /// <summary>Same metric expressed as frametime (ms), rounded like the original.</summary>
    public double Frametime(Metric metric)
    {
        if (Count == 0) return double.NaN;
        double value = metric switch
        {
            Metric.Max => _ftSorted[^1],
            Metric.P99 => Quantile(_ftSorted, 0.01),
            Metric.P95 => Quantile(_ftSorted, 0.05),
            Metric.Average => _sum / (double)Count,
            Metric.Median => Quantile(_ftSorted, 0.5),
            Metric.P5 => Quantile(_ftSorted, 0.95),
            Metric.P1 => Quantile(_ftSorted, 0.99),
            Metric.P0dot2 => Quantile(_ftSorted, 0.998),
            Metric.P0dot1 => Quantile(_ftSorted, 0.999),
            Metric.Low1Average => HighAverage(0.99),
            Metric.Low0dot2Average => HighAverage(0.998),
            Metric.Low0dot1Average => HighAverage(0.999),
            Metric.Low1Integral => HighIntegral(0.99),
            Metric.Low0dot2Integral => HighIntegral(0.998),
            Metric.Low0dot1Integral => HighIntegral(0.999),
            Metric.Min => _ftSorted[0],
            Metric.AdaptiveStd => FrametimeAdaptiveStd(),
            _ => double.NaN
        };
        return Round(value);
    }

    public static double Round(double value) => Math.Round(value, RoundingDigits, MidpointRounding.AwayFromZero);

    /// <summary>R-8 quantile, as MathNet.Numerics Statistics.Quantile, on data that is already sorted.</summary>
    private static double Quantile(double[] sorted, double tau)
    {
        double h = ((double)sorted.Length + 1.0 / 3.0) * tau + 1.0 / 3.0;
        int hf = (int)h;
        if (hf <= 0) return sorted[0];
        if (hf >= sorted.Length) return sorted[^1];
        double a = sorted[hf - 1];
        double b = sorted[hf];
        return a + (h - (double)hf) * (b - a);
    }

    // "x% low average": mean of every frametime at or above the quantile, summed in recording order.
    private double HighAverage(double p)
    {
        double quantile = Quantile(_ftSorted, p);
        return _ft.Where(e => e >= quantile).Average();
    }

    // "x% low integral": slowest frames that together make up x% of the total time.
    private double HighIntegral(double p)
    {
        double total = 0.0;
        for (int i = _ftSorted.Length - 1; i >= 0; i--) total += _ftSorted[i];
        double limit = total * (1.0 - p);
        double sum = 0.0;
        int index = _ftSorted.Length - 1;
        for (int i = _ftSorted.Length - 1; i >= 0; i--)
        {
            sum += _ftSorted[i];
            index = i;
            if (sum >= limit) break;
        }
        return _ftSorted[index];
    }

    private double FpsAdaptiveStd()
    {
        if (_ft.Count < 2) return double.NaN;
        int start = 0;
        double time = 0.0, fpsSum = 0.0, squares = 0.0;
        for (int j = 0; j < _ft.Count; j++)
        {
            time += _ft[j];
            fpsSum += _fps[j];
            for (; start < j && time - _ft[start] >= AverageWindowMs; start++)
            {
                time -= _ft[start];
                fpsSum -= _fps[start];
            }
            double mean = fpsSum / (double)(j - start + 1);
            double d = _fps[j] - mean;
            squares += d * d;
        }
        return Math.Sqrt(squares / (double)(_ft.Count - 1));
    }

    private double FrametimeAdaptiveStd()
    {
        double squares = 0.0;
        for (int i = 0; i < _ft.Count; i++)
        {
            double sum = 0.0;
            int n = 0;
            for (int k = i; k >= 0; k--)
            {
                sum += _ft[k];
                n++;
                if (sum >= AverageWindowMs) break;
            }
            squares += Math.Pow(_ft[i] - sum / (double)n, 2.0);
        }
        return Math.Sqrt(squares / (double)(_ft.Count - 1));
    }

    /// <summary>Smooth / low FPS / stuttering time split, as in the CapFrameX analysis page.</summary>
    public Smoothness GetSmoothness()
    {
        if (Count == 0) return default;
        double[] avg = MovingAverage();
        double stutter = 0.0, low = 0.0;
        for (int i = 0; i < avg.Length; i++)
        {
            if (_ft[i] > StutteringFactor * avg[i]) stutter += _ft[i];
            else if (_ft[i] <= StutteringFactor * avg[i] && 1000.0 / _ft[i] < LowFpsThreshold) low += _ft[i];
        }
        double stutterPct = 100.0 * stutter / _sum;
        double lowPct = 100.0 * low / _sum;
        double rest = _ft.Skip(1).Sum();
        static double R(double v, int d) => Math.Round(v, d, MidpointRounding.AwayFromZero);
        return new Smoothness(
            R(100.0 - (stutterPct + lowPct), 1), R(lowPct, 1), R(stutterPct, 1),
            R((1.0 - (stutterPct + lowPct) / 100.0) * rest / 1000.0, 2),
            R(lowPct / 100.0 * rest / 1000.0, 2),
            R(stutterPct / 100.0 * rest / 1000.0, 2));
    }

    private double[] MovingAverage()
    {
        int size = Convert.ToInt32(Math.Sqrt(_ft.Average()) * 10.0);
        var result = new double[_ft.Count];
        for (int i = 0; i < result.Length; i++)
        {
            double sum = 0.0;
            int n = 0;
            for (int k = i; k >= 0; k--)
            {
                // a spike (3x the previous frame) counts as the previous frame
                sum = (k <= 0 || !(_ft[k] > _ft[k - 1] * 3.0)) ? sum + _ft[k] : sum + _ft[k - 1];
                n++;
                if (n >= size) break;
            }
            result[i] = sum / (double)n;
        }
        return result;
    }
}
