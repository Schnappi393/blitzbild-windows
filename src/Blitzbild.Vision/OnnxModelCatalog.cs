using System.Security.Cryptography;

namespace Blitzbild.Vision;

public sealed record OnnxModelSpec(
    string Key,
    string DisplayName,
    string FileName,
    string DownloadUrl,
    string ExpectedSha256,
    long ApproximateBytes);

public static class OnnxModelCatalog
{
    public static OnnxModelSpec YuNet { get; } = new(
        Key: "yunet",
        DisplayName: "YuNet Gesichtserkennung",
        FileName: "face_detection_yunet_2023mar.onnx",
        DownloadUrl: "https://github.com/opencv/opencv_zoo/raw/main/models/face_detection_yunet/face_detection_yunet_2023mar.onnx",
        ExpectedSha256: "8f2383e4dd3cfbb4553ea8718107fc0423210dc964f9f4280604804ed2552fa4",
        ApproximateBytes: 232_589);

    public static OnnxModelSpec YoloV8n { get; } = new(
        Key: "yolov8n",
        DisplayName: "YOLOv8n Personenerkennung",
        FileName: "yolov8n.onnx",
        DownloadUrl: "https://huggingface.co/Kalray/yolov8/resolve/main/yolov8n.onnx",
        ExpectedSha256: "65158dad735be799c2466fa15e260c09558080bd530b42a8d0c3d1b419afd8b5",
        ApproximateBytes: 12_834_838);

    public static OnnxModelSpec U2NetP { get; } = new(
        Key: "u2netp",
        DisplayName: "U2-Netp Saliency",
        FileName: "u2netp.onnx",
        DownloadUrl: "https://github.com/danielgatis/rembg/releases/download/v0.0.0/u2netp.onnx",
        ExpectedSha256: "309c8469258dda742793dce0ebea8e6dd393174f89934733ecc8b14c76f4ddd8",
        ApproximateBytes: 4_574_861);

    public static OnnxModelSpec Nima { get; } = new(
        Key: "nima",
        DisplayName: "NIMA Ästhetik-Bewertung",
        FileName: "nima_mobilenet_aesthetic.onnx",
        DownloadUrl: "https://huggingface.co/cromsc/nima-mobilenet-aesthetic/resolve/main/nima_mobilenet_aesthetic.onnx",
        ExpectedSha256: "c58b0c39b5b8f752b1b0ebf10e07e48406780ce3bf9d4647f8c43898748fe69c",
        ApproximateBytes: 12_867_270);

    public static IReadOnlyList<OnnxModelSpec> All { get; } = [YuNet, YoloV8n, U2NetP, Nima];

    public static double TotalApproximateMegabytes =>
        Math.Round(All.Sum(m => m.ApproximateBytes) / (1024.0 * 1024.0), 1);
}

public sealed class OnnxModelManager
{
    public OnnxModelManager(string? modelsDirectory = null)
    {
        ModelsDirectory = modelsDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Blitzbild",
            "Models");
    }

    public string ModelsDirectory { get; }

    public string GetModelPath(OnnxModelSpec spec) =>
        Path.Combine(ModelsDirectory, spec.FileName);

    public bool IsModelPresent(OnnxModelSpec spec)
    {
        var path = GetModelPath(spec);
        return File.Exists(path) && new FileInfo(path).Length > 0;
    }

    public bool AreAllModelsPresent() =>
        OnnxModelCatalog.All.All(IsModelPresent);

    public IReadOnlyList<OnnxModelSpec> GetMissingModels() =>
        OnnxModelCatalog.All.Where(spec => !IsModelPresent(spec)).ToList();

    public async Task DownloadMissingModelsAsync(
        IProgress<ModelDownloadProgress>? progress = null,
        CancellationToken ct = default)
    {
        var missing = GetMissingModels();
        if (missing.Count == 0)
        {
            return;
        }

        Directory.CreateDirectory(ModelsDirectory);

        using var handler = new HttpClientHandler
        {
            AllowAutoRedirect = true
        };
        using var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromMinutes(10)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Blitzbild/1.0");

        for (var i = 0; i < missing.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var spec = missing[i];
            var targetPath = GetModelPath(spec);
            var tempPath = targetPath + "." + Guid.NewGuid().ToString("N") + ".tmp";

            try
            {
                using var response = await client.GetAsync(spec.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
                response.EnsureSuccessStatusCode();

                var totalBytes = response.Content.Headers.ContentLength ?? spec.ApproximateBytes;
                await using var netStream = await response.Content.ReadAsStreamAsync(ct);
                await using var fileStream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true);
                using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

                var buffer = new byte[65536];
                long received = 0;
                long lastReportBytes = 0;

                progress?.Report(new ModelDownloadProgress(spec.DisplayName, i + 1, missing.Count, 0, totalBytes));

                while (true)
                {
                    var read = await netStream.ReadAsync(buffer, ct);
                    if (read == 0)
                    {
                        break;
                    }

                    await fileStream.WriteAsync(buffer.AsMemory(0, read), ct);
                    hasher.AppendData(buffer, 0, read);
                    received += read;

                    if (received - lastReportBytes >= 65536 || received >= totalBytes)
                    {
                        lastReportBytes = received;
                        progress?.Report(new ModelDownloadProgress(spec.DisplayName, i + 1, missing.Count, received, totalBytes));
                    }
                }

                await fileStream.FlushAsync(ct);
                var actualSha = Convert.ToHexStringLower(hasher.GetHashAndReset());
                if (!string.Equals(actualSha, spec.ExpectedSha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException(
                        $"SHA-256-Prüfung für {spec.FileName} fehlgeschlagen (erwartet {spec.ExpectedSha256[..12]}…, erhalten {actualSha[..12]}…).");
                }

                fileStream.Close();
                File.Move(tempPath, targetPath, overwrite: true);
            }
            catch
            {
                try
                {
                    if (File.Exists(tempPath))
                    {
                        File.Delete(tempPath);
                    }
                }
                catch
                {
                    // Ignore temp cleanup errors.
                }
                throw;
            }
        }
    }
}
