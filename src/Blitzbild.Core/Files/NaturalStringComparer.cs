using System.Globalization;

namespace Blitzbild.Core.Files;

/// <summary>
/// Compares file names using natural numeric ordering (e.g., IMG_2 before IMG_10),
/// matching macOS localizedStandardCompare behavior consistently across Linux, Wine, and Windows.
/// </summary>
public sealed class NaturalStringComparer : IComparer<string>
{
    public static NaturalStringComparer Instance { get; } = new();

    private NaturalStringComparer()
    {
    }

    public int Compare(string? x, string? y)
    {
        if (ReferenceEquals(x, y))
        {
            return 0;
        }

        if (x is null)
        {
            return -1;
        }

        if (y is null)
        {
            return 1;
        }

        var ix = 0;
        var iy = 0;
        var cmpInfo = CultureInfo.CurrentCulture.CompareInfo;

        while (ix < x.Length && iy < y.Length)
        {
            var xIsDigit = IsAsciiDigit(x[ix]);
            var yIsDigit = IsAsciiDigit(y[iy]);

            if (xIsDigit && yIsDigit)
            {
                var xStart = ix;
                while (ix < x.Length && IsAsciiDigit(x[ix]))
                {
                    ix++;
                }

                var yStart = iy;
                while (iy < y.Length && IsAsciiDigit(y[iy]))
                {
                    iy++;
                }

                var numCmp = CompareNumericRun(x.AsSpan(xStart, ix - xStart), y.AsSpan(yStart, iy - yStart));
                if (numCmp != 0)
                {
                    return numCmp;
                }
            }
            else if (xIsDigit != yIsDigit)
            {
                // Digits sort before letters, consistent with localizedStandardCompare / StrCmpLogicalW.
                return xIsDigit ? -1 : 1;
            }
            else
            {
                var xStart = ix;
                while (ix < x.Length && !IsAsciiDigit(x[ix]))
                {
                    ix++;
                }

                var yStart = iy;
                while (iy < y.Length && !IsAsciiDigit(y[iy]))
                {
                    iy++;
                }

                var textCmp = cmpInfo.Compare(
                    x.AsSpan(xStart, ix - xStart),
                    y.AsSpan(yStart, iy - yStart),
                    CompareOptions.IgnoreCase);
                if (textCmp != 0)
                {
                    return textCmp;
                }
            }
        }

        if (ix < x.Length)
        {
            return 1;
        }

        if (iy < y.Length)
        {
            return -1;
        }

        // Tie-breaker for exact deterministic ordering (e.g. "01" vs "1", or case differences).
        return string.Compare(x, y, StringComparison.CurrentCulture);
    }

    private static int CompareNumericRun(ReadOnlySpan<char> a, ReadOnlySpan<char> b)
    {
        var aTrim = a.TrimStart('0');
        var bTrim = b.TrimStart('0');

        if (aTrim.Length != bTrim.Length)
        {
            return aTrim.Length.CompareTo(bTrim.Length);
        }

        var digitCmp = aTrim.SequenceCompareTo(bTrim);
        if (digitCmp != 0)
        {
            return digitCmp;
        }

        // Shorter leading-zero representation first (or longer? localizedStandardCompare puts "1" before "01").
        return a.Length.CompareTo(b.Length);
    }

    private static bool IsAsciiDigit(char c) => c is >= '0' and <= '9';
}
