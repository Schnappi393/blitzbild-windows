namespace Blitzbild.Vision;

/// <summary>
/// 1:1 port of Library.swift ranks(_:) percentile scoring.
/// </summary>
public static class PercentileRanker
{
    public static Dictionary<string, int> ComputeScores(IReadOnlyDictionary<string, CompositionMetrics> entries)
    {
        if (entries.Count == 0)
        {
            return new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        }

        var gPct = ComputePercentiles(entries.Values.Select(v => v.Golden));
        var dPct = ComputePercentiles(entries.Values.Select(v => v.Diagonal));
        var aPct = ComputePercentiles(entries.Values.Where(v => v.Aesthetic.HasValue).Select(v => v.Aesthetic!.Value));

        var result = new Dictionary<string, int>(entries.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in entries)
        {
            var geometry = (gPct[value.Golden] + dPct[value.Diagonal]) / 2.0;
            var overall = value.Aesthetic.HasValue && aPct.TryGetValue(value.Aesthetic.Value, out var aesPct)
                ? geometry * 0.55 + aesPct * 0.45
                : geometry;
            result[key] = (int)Math.Round(overall * 100.0, MidpointRounding.AwayFromZero);
        }

        return result;
    }

    private static Dictionary<double, double> ComputePercentiles(IEnumerable<double> values)
    {
        var sorted = values.OrderBy(v => v).ToList();
        var result = new Dictionary<double, double>();
        for (var i = 0; i < sorted.Count; i++)
        {
            var n = sorted[i];
            if (!result.ContainsKey(n))
            {
                result[n] = sorted.Count == 1 ? 0.5 : (double)i / (sorted.Count - 1);
            }
        }

        return result;
    }
}
