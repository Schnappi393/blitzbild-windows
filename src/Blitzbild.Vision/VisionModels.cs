namespace Blitzbild.Vision;

public sealed record CompositionMetrics(double Golden, double Diagonal, double? Aesthetic);

public enum ExposureStatus
{
    Ok,
    Underexposed,
    Overexposed,
    HighContrastClipping
}

public sealed record TechnicalMetrics(
    double SharpnessScore,
    double LaplacianVariance,
    double MeanLuminance,
    double HighlightClippedRatio,
    double ShadowClippedRatio,
    bool IsSoft,
    ExposureStatus Exposure);

public sealed record LocalAnalysisResult(
    CompositionMetrics Metrics,
    TechnicalMetrics Technical,
    bool UsedOnnx);

public sealed record VisionCacheEntry(
    long ModifiedTicksUtc,
    long FileSize,
    bool UsedOnnx,
    CompositionMetrics Metrics,
    TechnicalMetrics Technical);

public readonly record struct MotifPoint(double NormX, double NormY, double Weight);

public sealed record ModelDownloadProgress(
    string ModelName,
    int CurrentModelIndex,
    int TotalModels,
    long BytesReceived,
    long? TotalBytes);
