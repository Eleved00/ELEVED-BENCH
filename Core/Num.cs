using System.Globalization;
using System.Runtime.InteropServices;

namespace ElevedBench.Core;

/// <summary>
/// Exact text / double conversion. The parser and the "shortest text" of .NET Framework can differ in the last bit from
/// the .NET that CapFrameX uses; these give the same result, always correctly rounded.
/// </summary>
internal static unsafe class Num
{
    [DllImport("ucrtbase.dll", CallingConvention = CallingConvention.Cdecl)] private static extern double strtod(byte* text, byte** end);
    [DllImport("ucrtbase.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int _ecvt_s(byte* buffer, nint size, double value, int digits, out int point, out int negative);

    private static readonly double[] Pow10 = [1e0, 1e1, 1e2, 1e3, 1e4, 1e5, 1e6, 1e7, 1e8, 1e9, 1e10, 1e11, 1e12, 1e13, 1e14, 1e15, 1e16, 1e17, 1e18, 1e19, 1e20, 1e21, 1e22];

    public static double Parse(string s) => TryParse(s, out double v) ? v : throw new FormatException($"Not a number: {s}");

    public static bool TryParse(string? s, out double value)
    {
        if (s == null) { value = 0; return false; }
        fixed (char* p = s)
            if (Plain(p, s.Length, out value)) return true;
        return double.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out value); // "NaN", "1,000", spaces...
    }

    /// <summary>Plain numbers: sign, digits, point, exponent.</summary>
    public static bool Plain(char* p, int length, out double value)
    {
        value = 0;
        int i = 0, digits = 0, kept = 0, scale = 0;
        ulong mantissa = 0;
        bool negative = false, point = false, exact = true;
        if (i < length && (p[i] == '-' || p[i] == '+')) negative = p[i++] == '-';
        for (; i < length; i++)
        {
            int c = p[i] - '0';
            if ((uint)c <= 9)
            {
                digits++;
                if (kept < 18) { mantissa = mantissa * 10 + (uint)c; if (mantissa != 0) kept++; if (point) scale--; }
                else { if (c != 0) exact = false; if (!point) scale++; }
            }
            else if (p[i] == '.' && !point) point = true;
            else break;
        }
        if (digits == 0) return false;
        if (i < length && (p[i] == 'e' || p[i] == 'E'))
        {
            i++;
            bool down = false;
            if (i < length && (p[i] == '-' || p[i] == '+')) down = p[i++] == '-';
            int e = 0, from = i;
            for (; i < length && (uint)(p[i] - '0') <= 9; i++) if (e < 100000) e = e * 10 + (p[i] - '0');
            if (i == from) return false;
            scale += down ? -e : e;
        }
        if (i != length) return false;
        if (exact && mantissa <= 1UL << 53 && scale is >= -22 and <= 22)
        {
            // Both numbers are exact doubles: one operation, one correct rounding.
            value = scale < 0 ? (double)(long)mantissa / Pow10[-scale] : (double)(long)mantissa * Pow10[scale];
            if (negative) value = -value;
            return true;
        }
        if (length > 500) return false;
        byte* text = stackalloc byte[length + 1];
        for (int k = 0; k < length; k++) text[k] = (byte)p[k];
        text[length] = 0;
        value = strtod(text, null);
        return true;
    }

    /// <summary>Exactly half way after an even digit: .NET keeps the even digit, the C library rounds up.</summary>
    private static bool Tie(byte* exact, int precision)
    {
        if (exact[precision] != '5' || (exact[precision - 1] & 1) != 0) return false;
        for (int i = precision + 1; i < 40; i++) if (exact[i] != '0') return false;
        return true;
    }

    /// <summary>Shortest text that gives back the same double.</summary>
    public static string Format(double v)
    {
        if (double.IsNaN(v) || double.IsInfinity(v)) return v.ToString(CultureInfo.InvariantCulture);
        if (v == 0) return 1 / v < 0 ? "-0" : "0";
        byte* digits = stackalloc byte[48];
        byte* more = stackalloc byte[48];
        char* text = stackalloc char[48];
        for (int precision = Math.Abs(v) < 1e-290 ? 1 : 15; ; precision++)
        {
            _ecvt_s(digits, 48, v, precision, out int point, out int negative);
            _ecvt_s(more, 48, v, 40, out int exactPoint, out _);
            if (Tie(more, precision)) { point = exactPoint; for (int i = 0; i < precision; i++) digits[i] = more[i]; }
            int count = precision, n = 0;
            while (count > 1 && digits[count - 1] == '0') count--;
            if (negative != 0) text[n++] = '-';
            if (point is > 17 or < -3)
            {
                text[n++] = (char)digits[0];
                if (count > 1) { text[n++] = '.'; for (int i = 1; i < count; i++) text[n++] = (char)digits[i]; }
                int e = point - 1;
                text[n++] = 'E'; text[n++] = e < 0 ? '-' : '+';
                e = Math.Abs(e);
                if (e >= 100) text[n++] = (char)('0' + e / 100);
                text[n++] = (char)('0' + e / 10 % 10); text[n++] = (char)('0' + e % 10);
            }
            else
            {
                if (point <= 0) { text[n++] = '0'; text[n++] = '.'; for (int i = point; i < 0; i++) text[n++] = '0'; }
                for (int i = 0; i < count; i++) { if (i == point && i > 0) text[n++] = '.'; text[n++] = (char)digits[i]; }
                for (int i = count; i < point; i++) text[n++] = '0';
            }
            if (precision == 17 || (Plain(text, n, out double back) && back == v)) return new string(text, 0, n);
        }
    }
}
