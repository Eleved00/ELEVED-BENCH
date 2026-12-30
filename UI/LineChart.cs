using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace ElevedBench.UI;

public sealed record ChartSeries(string Name, Brush Brush, double[] X, double[] Y, double Thickness = 1.5);

/// <summary>
/// Minimal line chart. Lines are reduced to the min/max of every pixel column, so no spike is ever hidden;
/// this affects drawing only, metrics always use every frame.
/// </summary>
public sealed class LineChart : FrameworkElement
{
    private const double Left = 48, Right = 14, Top = 12, Bottom = 26;
    private static readonly Typeface Face = new("Segoe UI Variable Text, Segoe UI");
    private static readonly Brush Ink = Frozen(0xFF, 0xCF, 0xC6, 0xE0), Muted = Frozen(0xFF, 0x8F, 0x86, 0xA4);
    private static readonly Pen Grid = FrozenPen(Frozen(0x16, 0xD6, 0xBE, 0xFF), 1), Axis = FrozenPen(Frozen(0x38, 0xD6, 0xBE, 0xFF), 1), Cross = FrozenPen(Frozen(0x70, 0xF3, 0xEE, 0xFB), 1);
    private static readonly Brush TipBack = Frozen(0xF2, 0x1C, 0x13, 0x2B);
    private static readonly Pen TipEdge = FrozenPen(Frozen(0x50, 0xD6, 0xBE, 0xFF), 1), DotRing = FrozenPen(Frozen(0xFF, 0x14, 0x0D, 0x1F), 2);

    private readonly DrawingVisual _hover = new();
    private IReadOnlyList<ChartSeries> _series = [];
    private string _unit = "";
    private double _xMax = 1, _yMax = 1;

    public LineChart()
    {
        AddVisualChild(_hover);
        ClipToBounds = true;
    }

    protected override int VisualChildrenCount => 1;
    protected override Visual GetVisualChild(int index) => _hover;

    private static Brush Frozen(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    private static Pen FrozenPen(Brush brush, double width)
    {
        var pen = new Pen(brush, width);
        pen.Freeze();
        return pen;
    }

    public void SetSeries(IReadOnlyList<ChartSeries> series, string unit)
    {
        _series = series;
        _unit = unit;
        double x = 0, y = 0;
        foreach (ChartSeries s in series)
        {
            foreach (double v in s.X) if (v > x) x = v;
            foreach (double v in s.Y) if (v > y && double.IsFinite(v)) y = v;
        }
        _xMax = x > 0 ? x : 1;
        _yMax = y > 0 ? y : 1;
        ClearHover();
        InvalidateVisual();
    }

    private FormattedText Text(string s, Brush brush, double size = 11, bool bold = false)
    {
        var t = new FormattedText(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face, size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        if (bold) t.SetFontWeight(FontWeights.SemiBold);
        return t;
    }

    private static double NiceStep(double range, int target)
    {
        double raw = range / target, mag = Math.Pow(10, Math.Floor(Math.Log10(raw))), n = raw / mag;
        return (n <= 1 ? 1 : n <= 2 ? 2 : n <= 5 ? 5 : 10) * mag;
    }

    private static string Label(double v) => Math.Round(v, 3).ToString("0.###", CultureInfo.InvariantCulture);

    private Rect Plot => new(Left, Top, Math.Max(1, ActualWidth - Left - Right), Math.Max(1, ActualHeight - Top - Bottom));

    private double YTop
    {
        get { double step = NiceStep(_yMax, 5); return Math.Ceiling(_yMax * 1.02 / step) * step; }
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize)); // hit test area
        if (ActualWidth < 120 || ActualHeight < 80) return;
        Rect p = Plot;
        double yTop = YTop, yStep = NiceStep(_yMax, 5);
        if (_series.Count == 0) return;

        for (int i = 0; i * yStep <= yTop + yStep * 1e-6; i++)
        {
            double y = Math.Round(p.Bottom - i * yStep / yTop * p.Height) + 0.5;
            dc.DrawLine(i == 0 ? Axis : Grid, new Point(p.Left, y), new Point(p.Right, y));
            FormattedText t = Text(Label(i * yStep), Muted);
            dc.DrawText(t, new Point(p.Left - 8 - t.Width, y - t.Height / 2));
        }
        double xStep = NiceStep(_xMax, Math.Max(3, (int)(p.Width / 110)));
        for (int i = 0; i * xStep <= _xMax * (1 + 1e-9); i++)
        {
            FormattedText t = Text(Label(i * xStep) + " s", Muted);
            double x = p.Left + i * xStep / _xMax * p.Width;
            if (x + t.Width / 2 > ActualWidth) break;
            dc.DrawText(t, new Point(x - t.Width / 2, p.Bottom + 6));
        }
        dc.DrawText(Text(_unit, Muted, 10.5), new Point(p.Left + 6, p.Top - 9));

        dc.PushClip(new RectangleGeometry(new Rect(p.Left, p.Top - 2, p.Width + 2, p.Height + 4)));
        foreach (ChartSeries s in _series)
        {
            var pen = new Pen(s.Brush, s.Thickness) { LineJoin = PenLineJoin.Bevel };
            pen.Freeze();
            dc.DrawGeometry(null, pen, Build(s, p, yTop));
        }
        dc.Pop();
    }

    private Geometry Build(ChartSeries s, Rect p, double yTop)
    {
        var g = new StreamGeometry();
        using (StreamGeometryContext c = g.Open())
        {
            double kx = p.Width / _xMax, ky = p.Height / yTop;
            int n = Math.Min(s.X.Length, s.Y.Length);
            bool open = false;
            void Add(double x, double y)
            {
                var pt = new Point(p.Left + x, p.Bottom - y * ky);
                if (open) c.LineTo(pt, true, false);
                else { c.BeginFigure(pt, false, false); open = true; }
            }
            int i = 0;
            while (i < n)
            {
                if (!double.IsFinite(s.Y[i])) { open = false; i++; continue; }
                // One pixel column: first, min, max, last, in time order.
                int column = (int)(s.X[i] * kx), start = i, min = i, max = i;
                while (i + 1 < n && double.IsFinite(s.Y[i + 1]) && (int)(s.X[i + 1] * kx) == column)
                {
                    i++;
                    if (s.Y[i] < s.Y[min]) min = i;
                    if (s.Y[i] > s.Y[max]) max = i;
                }
                Add(s.X[start] * kx, s.Y[start]);
                int a = Math.Min(min, max), b = Math.Max(min, max);
                if (a > start && a < i) Add(s.X[a] * kx, s.Y[a]);
                if (b > start && b < i && b != a) Add(s.X[b] * kx, s.Y[b]);
                if (i > start) Add(s.X[i] * kx, s.Y[i]);
                i++;
            }
        }
        g.Freeze();
        return g;
    }

    private void ClearHover() { using DrawingContext dc = _hover.RenderOpen(); }

    protected override void OnMouseLeave(MouseEventArgs e) => ClearHover();

    protected override void OnMouseMove(MouseEventArgs e)
    {
        Rect p = Plot;
        Point m = e.GetPosition(this);
        if (_series.Count == 0 || !p.Contains(m)) { ClearHover(); return; }
        double time = (m.X - p.Left) / p.Width * _xMax, yTop = YTop;

        using DrawingContext dc = _hover.RenderOpen();
        dc.DrawLine(Cross, new Point(Math.Round(m.X) + 0.5, p.Top), new Point(Math.Round(m.X) + 0.5, p.Bottom));
        var rows = new List<(Brush Brush, FormattedText Name, FormattedText Value)>();
        foreach (ChartSeries s in _series)
        {
            int i = Nearest(s.X, time);
            if (i < 0 || i >= s.Y.Length || time > s.X[^1] + _xMax * 0.01) continue;
            bool ok = double.IsFinite(s.Y[i]);
            if (ok) dc.DrawEllipse(s.Brush, DotRing, new Point(p.Left + s.X[i] / _xMax * p.Width, p.Bottom - s.Y[i] / yTop * p.Height), 5, 5);
            rows.Add((s.Brush, Text(s.Name, Ink, 11.5), Text(ok ? s.Y[i].ToString(_unit == "ms" ? "0.00" : "0.0", CultureInfo.InvariantCulture) + " " + _unit : "–", Brushes.White, 11.5, true)));
        }
        if (rows.Count == 0) return;
        FormattedText head = Text(time.ToString("0.00", CultureInfo.InvariantCulture) + " s", Muted);
        double names = rows.Max(r => r.Name.Width), values = rows.Max(r => r.Value.Width);
        double w = Math.Max(names + values + 48, head.Width + 20), h = 26 + rows.Count * 18 + 4;
        double x = m.X + 14 + w > ActualWidth ? m.X - 14 - w : m.X + 14;
        double y = Math.Clamp(m.Y - h / 2, 2, Math.Max(2, ActualHeight - h - 2));
        dc.DrawRoundedRectangle(TipBack, TipEdge, new Rect(x, y, w, h), 7, 7);
        dc.DrawText(head, new Point(x + 10, y + 6));
        for (int i = 0; i < rows.Count; i++)
        {
            double ry = y + 24 + i * 18;
            dc.DrawRoundedRectangle(rows[i].Brush, null, new Rect(x + 10, ry + 7, 10, 3), 1.5, 1.5);
            dc.DrawText(rows[i].Name, new Point(x + 26, ry));
            dc.DrawText(rows[i].Value, new Point(x + w - 10 - rows[i].Value.Width, ry));
        }
    }

    private static int Nearest(double[] x, double value)
    {
        if (x.Length == 0) return -1;
        int i = Array.BinarySearch(x, value);
        if (i >= 0) return i;
        i = ~i;
        if (i == 0) return 0;
        if (i >= x.Length) return x.Length - 1;
        return value - x[i - 1] < x[i] - value ? i - 1 : i;
    }
}
