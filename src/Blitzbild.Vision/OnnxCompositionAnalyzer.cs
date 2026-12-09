using Blitzbild.Imaging;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Blitzbild.Vision;

public sealed class OnnxCompositionAnalyzer : IDisposable
{
    private readonly record struct Box(float X1, float Y1, float X2, float Y2, float Score);

    private readonly OnnxModelManager _modelManager;
    private readonly object _sessionGate = new();

    private InferenceSession? _yunet;
    private InferenceSession? _yolo;
    private InferenceSession? _u2netp;
    private InferenceSession? _nima;
    private bool _sessionsLoaded;
    private bool _disposed;

    public OnnxCompositionAnalyzer(OnnxModelManager modelManager)
    {
        _modelManager = modelManager;
    }

    public LocalAnalysisResult Analyze(DecodedImage image, bool allowOnnx, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ct.ThrowIfCancellationRequested();

        var technical = TechnicalQualityAnalyzer.Analyze(image);
        List<MotifPoint> motifs = [];
        double? aesthetic = null;
        var usedOnnx = false;

        if (allowOnnx && TryEnsureSessions())
        {
            try
            {
                ct.ThrowIfCancellationRequested();
                motifs.AddRange(RunYuNetFaces(image));

                ct.ThrowIfCancellationRequested();
                motifs.AddRange(RunYoloPersons(image));

                ct.ThrowIfCancellationRequested();
                motifs.AddRange(RunU2NetSaliency(image));

                ct.ThrowIfCancellationRequested();
                aesthetic = RunNimaAesthetics(image);

                usedOnnx = true;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // Fall back to pure-C# saliency if any ONNX runtime invocation fails.
                motifs.Clear();
                aesthetic = null;
                usedOnnx = false;
            }
        }

        if (!usedOnnx)
        {
            ct.ThrowIfCancellationRequested();
            motifs.AddRange(SpectralResidualSaliency.ExtractMotifs(image));
        }

        var metrics = GeometryAnalyzer.Evaluate(image, motifs, aesthetic);
        return new LocalAnalysisResult(metrics, technical, usedOnnx);
    }

    private bool TryEnsureSessions()
    {
        if (_sessionsLoaded)
        {
            return _yunet is not null && _yolo is not null && _u2netp is not null && _nima is not null;
        }

        lock (_sessionGate)
        {
            if (_disposed)
            {
                return false;
            }

            if (_sessionsLoaded)
            {
                return _yunet is not null && _yolo is not null && _u2netp is not null && _nima is not null;
            }

            if (!_modelManager.AreAllModelsPresent())
            {
                return false;
            }

            try
            {
                var opts = CreateSessionOptions();
                _yunet = new InferenceSession(_modelManager.GetModelPath(OnnxModelCatalog.YuNet), opts);
                _yolo = new InferenceSession(_modelManager.GetModelPath(OnnxModelCatalog.YoloV8n), opts);
                _u2netp = new InferenceSession(_modelManager.GetModelPath(OnnxModelCatalog.U2NetP), opts);
                _nima = new InferenceSession(_modelManager.GetModelPath(OnnxModelCatalog.Nima), opts);
                _sessionsLoaded = true;
                return true;
            }
            catch
            {
                DisposeSessions();
                _sessionsLoaded = false;
                return false;
            }
        }
    }

    private static SessionOptions CreateSessionOptions()
    {
        var opts = new SessionOptions
        {
            IntraOpNumThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 4),
            InterOpNumThreads = 1,
            ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL
        };
        return opts;
    }

    private IReadOnlyList<MotifPoint> RunYuNetFaces(DecodedImage image)
    {
        const int size = 640;
        var scale = Math.Min((float)size / image.Width, (float)size / image.Height);
        var scaledW = Math.Max(1, (int)Math.Round(image.Width * scale));
        var scaledH = Math.Max(1, (int)Math.Round(image.Height * scale));

        var tensor = new DenseTensor<float>([1, 3, size, size]);
        var planeSize = size * size;
        var buf = tensor.Buffer.Span;

        for (var y = 0; y < scaledH; y++)
        {
            var sy = (y + 0.5f) * image.Height / scaledH - 0.5f;
            var rowOff = y * size;
            for (var x = 0; x < scaledW; x++)
            {
                var sx = (x + 0.5f) * image.Width / scaledW - 0.5f;
                var (b, g, r) = SampleBilinearBgra(image, sx, sy);
                var idx = rowOff + x;
                buf[idx] = b;
                buf[planeSize + idx] = g;
                buf[2 * planeSize + idx] = r;
            }
        }

        var inputName = _yunet!.InputMetadata.Keys.First();
        using var results = _yunet.Run([NamedOnnxValue.CreateFromTensor(inputName, tensor)]);
        var byName = results.ToDictionary(r => r.Name, r => r.AsTensor<float>());

        var candidates = new List<Box>();
        int[] strides = [8, 16, 32];
        foreach (var stride in strides)
        {
            var cols = size / stride;
            var rows = size / stride;
            var cls = byName[$"cls_{stride}"];
            var obj = byName[$"obj_{stride}"];
            var bbox = byName[$"bbox_{stride}"];

            for (var r = 0; r < rows; r++)
            {
                for (var c = 0; c < cols; c++)
                {
                    var idx = r * cols + c;
                    var clsScore = Math.Clamp(cls[0, idx, 0], 0f, 1f);
                    var objScore = Math.Clamp(obj[0, idx, 0], 0f, 1f);
                    var score = MathF.Sqrt(clsScore * objScore);
                    if (score < 0.6f)
                    {
                        continue;
                    }

                    var cx = (c + bbox[0, idx, 0]) * stride;
                    var cy = (r + bbox[0, idx, 1]) * stride;
                    var bw = MathF.Exp(bbox[0, idx, 2]) * stride;
                    var bh = MathF.Exp(bbox[0, idx, 3]) * stride;

                    candidates.Add(new Box(cx - bw / 2f, cy - bh / 2f, cx + bw / 2f, cy + bh / 2f, score));
                }
            }
        }

        var kept = ApplyNms(candidates, 0.3f);
        var motifs = new List<MotifPoint>(kept.Count);
        foreach (var box in kept)
        {
            var cx = Math.Clamp(((box.X1 + box.X2) * 0.5f) / scaledW, 0f, 1f);
            var cy = Math.Clamp(((box.Y1 + box.Y2) * 0.5f) / scaledH, 0f, 1f);
            motifs.Add(new MotifPoint(cx, cy, 1.0));
        }

        return motifs;
    }

    private IReadOnlyList<MotifPoint> RunYoloPersons(DecodedImage image)
    {
        const int size = 640;
        var scale = Math.Min((float)size / image.Width, (float)size / image.Height);
        var newW = Math.Max(1, (int)Math.Round(image.Width * scale));
        var newH = Math.Max(1, (int)Math.Round(image.Height * scale));
        var padX = (size - newW) / 2;
        var padY = (size - newH) / 2;

        var tensor = new DenseTensor<float>([1, 3, size, size]);
        var buf = tensor.Buffer.Span;
        buf.Fill(114f / 255f);

        var planeSize = size * size;
        for (var y = 0; y < newH; y++)
        {
            var sy = (y + 0.5f) * image.Height / newH - 0.5f;
            var dstRow = (y + padY) * size + padX;
            for (var x = 0; x < newW; x++)
            {
                var sx = (x + 0.5f) * image.Width / newW - 0.5f;
                var (b, g, r) = SampleBilinearBgra(image, sx, sy);
                var idx = dstRow + x;
                buf[idx] = r / 255f;
                buf[planeSize + idx] = g / 255f;
                buf[2 * planeSize + idx] = b / 255f;
            }
        }

        var inputName = _yolo!.InputMetadata.Keys.First();
        using var results = _yolo.Run([NamedOnnxValue.CreateFromTensor(inputName, tensor)]);
        var output = results.First().AsTensor<float>();

        const int numAnchors = 8400;
        var candidates = new List<Box>();
        for (var i = 0; i < numAnchors; i++)
        {
            var personScore = output[0, 4, i];
            if (personScore < 0.45f)
            {
                continue;
            }

            var cx = output[0, 0, i];
            var cy = output[0, 1, i];
            var bw = output[0, 2, i];
            var bh = output[0, 3, i];
            candidates.Add(new Box(cx - bw / 2f, cy - bh / 2f, cx + bw / 2f, cy + bh / 2f, personScore));
        }

        var kept = ApplyNms(candidates, 0.45f);
        var motifs = new List<MotifPoint>(kept.Count);
        foreach (var box in kept)
        {
            var cx = Math.Clamp((((box.X1 + box.X2) * 0.5f) - padX) / newW, 0f, 1f);
            var cy = Math.Clamp((((box.Y1 + box.Y2) * 0.5f) - padY) / newH, 0f, 1f);
            motifs.Add(new MotifPoint(cx, cy, 0.6));
        }

        return motifs;
    }

    private IReadOnlyList<MotifPoint> RunU2NetSaliency(DecodedImage image)
    {
        const int size = 320;
        const int grid = 64;

        var tensor = new DenseTensor<float>([1, 3, size, size]);
        var buf = tensor.Buffer.Span;
        var planeSize = size * size;

        for (var y = 0; y < size; y++)
        {
            var sy = (y + 0.5f) * image.Height / size - 0.5f;
            var rowOff = y * size;
            for (var x = 0; x < size; x++)
            {
                var sx = (x + 0.5f) * image.Width / size - 0.5f;
                var (b, g, r) = SampleBilinearBgra(image, sx, sy);
                var idx = rowOff + x;
                buf[idx] = (r / 255f - 0.485f) / 0.229f;
                buf[planeSize + idx] = (g / 255f - 0.456f) / 0.224f;
                buf[2 * planeSize + idx] = (b / 255f - 0.406f) / 0.225f;
            }
        }

        var inputName = _u2netp!.InputMetadata.Keys.First();
        using var results = _u2netp.Run([NamedOnnxValue.CreateFromTensor(inputName, tensor)]);
        var mask = results.First().AsTensor<float>();

        var min = float.MaxValue;
        var max = float.MinValue;
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var v = mask[0, 0, y, x];
                if (v < min) min = v;
                if (v > max) max = v;
            }
        }

        var range = max - min;
        if (range < 1e-5f)
        {
            return [];
        }

        // Downsample 320x320 -> 64x64 (5x5 block average) for fast connected-component extraction.
        var map64 = new double[grid * grid];
        const int block = size / grid;
        for (var gy = 0; gy < grid; gy++)
        {
            for (var gx = 0; gx < grid; gx++)
            {
                double acc = 0;
                for (var dy = 0; dy < block; dy++)
                {
                    for (var dx = 0; dx < block; dx++)
                    {
                        acc += (mask[0, 0, gy * block + dy, gx * block + dx] - min) / range;
                    }
                }
                map64[gy * grid + gx] = acc / (block * block);
            }
        }

        return ExtractMaskMotifs(map64, grid, grid);
    }

    private static IReadOnlyList<MotifPoint> ExtractMaskMotifs(double[] map, int width, int height)
    {
        const double threshold = 0.5;
        const int minPixels = 20;
        var visited = new bool[map.Length];
        var queue = new Queue<int>();
        var regions = new List<(double Mass, double Cx, double Cy)>();

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var start = y * width + x;
                if (visited[start] || map[start] < threshold)
                {
                    continue;
                }

                visited[start] = true;
                queue.Enqueue(start);
                var count = 0;
                var mass = 0.0;
                var wx = 0.0;
                var wy = 0.0;

                while (queue.Count > 0)
                {
                    var cur = queue.Dequeue();
                    var cy = cur / width;
                    var cx = cur % width;
                    var val = map[cur];
                    count++;
                    mass += val;
                    wx += cx * val;
                    wy += cy * val;

                    for (var dy = -1; dy <= 1; dy++)
                    {
                        for (var dx = -1; dx <= 1; dx++)
                        {
                            if (dx == 0 && dy == 0) continue;
                            var nx = cx + dx;
                            var ny = cy + dy;
                            if ((uint)nx >= (uint)width || (uint)ny >= (uint)height) continue;
                            var nIdx = ny * width + nx;
                            if (!visited[nIdx] && map[nIdx] >= threshold)
                            {
                                visited[nIdx] = true;
                                queue.Enqueue(nIdx);
                            }
                        }
                    }
                }

                if (count >= minPixels && mass > 0)
                {
                    regions.Add((mass, (wx / mass + 0.5) / width, (wy / mass + 0.5) / height));
                }
            }
        }

        return regions
            .OrderByDescending(r => r.Mass)
            .Take(3)
            .Select(r => new MotifPoint(r.Cx, r.Cy, 0.8))
            .ToList();
    }

    private double RunNimaAesthetics(DecodedImage image)
    {
        const int size = 224;
        // NIMA MobileNet expects NHWC [1, 224, 224, 3] RGB normalized to [-1, 1].
        var tensor = new DenseTensor<float>([1, size, size, 3]);
        var buf = tensor.Buffer.Span;

        for (var y = 0; y < size; y++)
        {
            var sy = (y + 0.5f) * image.Height / size - 0.5f;
            for (var x = 0; x < size; x++)
            {
                var sx = (x + 0.5f) * image.Width / size - 0.5f;
                var (b, g, r) = SampleBilinearBgra(image, sx, sy);
                var off = (y * size + x) * 3;
                buf[off] = r / 127.5f - 1.0f;
                buf[off + 1] = g / 127.5f - 1.0f;
                buf[off + 2] = b / 127.5f - 1.0f;
            }
        }

        var inputName = _nima!.InputMetadata.Keys.First();
        using var results = _nima.Run([NamedOnnxValue.CreateFromTensor(inputName, tensor)]);
        var scores = results.First().AsTensor<float>();

        var probs = new double[10];
        var sum = 0.0;
        var needsSoftmax = false;
        for (var i = 0; i < 10; i++)
        {
            var v = scores[0, i];
            if (v < 0f) needsSoftmax = true;
            probs[i] = v;
            sum += v;
        }

        if (needsSoftmax || Math.Abs(sum - 1.0) > 0.05)
        {
            var maxLogit = probs.Max();
            var expSum = 0.0;
            for (var i = 0; i < 10; i++)
            {
                probs[i] = Math.Exp(probs[i] - maxLogit);
                expSum += probs[i];
            }
            for (var i = 0; i < 10; i++)
            {
                probs[i] /= expSum;
            }
        }

        var meanScore = 0.0;
        for (var i = 0; i < 10; i++)
        {
            meanScore += (i + 1) * probs[i];
        }

        return meanScore;
    }

    private static List<Box> ApplyNms(List<Box> boxes, float iouThreshold)
    {
        if (boxes.Count <= 1)
        {
            return boxes;
        }

        boxes.Sort((a, b) => b.Score.CompareTo(a.Score));
        var kept = new List<Box>();

        foreach (var candidate in boxes)
        {
            var suppressed = false;
            foreach (var existing in kept)
            {
                if (IoU(candidate, existing) > iouThreshold)
                {
                    suppressed = true;
                    break;
                }
            }

            if (!suppressed)
            {
                kept.Add(candidate);
            }
        }

        return kept;
    }

    private static float IoU(Box a, Box b)
    {
        var ix1 = Math.Max(a.X1, b.X1);
        var iy1 = Math.Max(a.Y1, b.Y1);
        var ix2 = Math.Min(a.X2, b.X2);
        var iy2 = Math.Min(a.Y2, b.Y2);
        var iw = Math.Max(0f, ix2 - ix1);
        var ih = Math.Max(0f, iy2 - iy1);
        var inter = iw * ih;
        if (inter <= 0f)
        {
            return 0f;
        }

        var areaA = Math.Max(0f, a.X2 - a.X1) * Math.Max(0f, a.Y2 - a.Y1);
        var areaB = Math.Max(0f, b.X2 - b.X1) * Math.Max(0f, b.Y2 - b.Y1);
        return inter / Math.Max(1e-6f, areaA + areaB - inter);
    }

    private static (float B, float G, float R) SampleBilinearBgra(DecodedImage image, float sx, float sy)
    {
        var maxX = image.Width - 1;
        var maxY = image.Height - 1;
        var fx = Math.Clamp(sx, 0f, maxX);
        var fy = Math.Clamp(sy, 0f, maxY);

        var x0 = (int)fx;
        var y0 = (int)fy;
        var x1 = Math.Min(x0 + 1, maxX);
        var y1 = Math.Min(y0 + 1, maxY);
        var dx = fx - x0;
        var dy = fy - y0;

        var px = image.Pixels;
        var stride = image.Stride;

        var i00 = y0 * stride + x0 * 4;
        var i10 = y0 * stride + x1 * 4;
        var i01 = y1 * stride + x0 * 4;
        var i11 = y1 * stride + x1 * 4;

        var w00 = (1f - dx) * (1f - dy);
        var w10 = dx * (1f - dy);
        var w01 = (1f - dx) * dy;
        var w11 = dx * dy;

        var b = px[i00] * w00 + px[i10] * w10 + px[i01] * w01 + px[i11] * w11;
        var g = px[i00 + 1] * w00 + px[i10 + 1] * w10 + px[i01 + 1] * w01 + px[i11 + 1] * w11;
        var r = px[i00 + 2] * w00 + px[i10 + 2] * w10 + px[i01 + 2] * w01 + px[i11 + 2] * w11;
        return (b, g, r);
    }

    private void DisposeSessions()
    {
        _yunet?.Dispose();
        _yolo?.Dispose();
        _u2netp?.Dispose();
        _nima?.Dispose();
        _yunet = null;
        _yolo = null;
        _u2netp = null;
        _nima = null;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        lock (_sessionGate)
        {
            DisposeSessions();
        }
    }
}
