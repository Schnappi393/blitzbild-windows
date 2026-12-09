using System.Buffers.Binary;
using System.Text;

namespace Blitzbild.Imaging;

public sealed record RawPreviewResult(byte[] JpegBytes, int? FallbackExifOrientation);

/// <summary>
/// Fast pure-C# extractor for embedded JPEG previews inside camera RAW files
/// (DNG, CR2, CR3, NEF, NRW, ARW, RAF, ORF, RW2, PEF, SRW), avoiding slow full demosaicing.
/// </summary>
public static class RawPreviewExtractor
{
    private const int MinJpegCandidateBytes = 512;
    private const int GoodJpegCandidateBytes = 16384;
    private const int MaxScanBytes = 10 * 1024 * 1024;

    public static RawPreviewResult? TryExtractPreview(string filePath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return null;
        }

        ct.ThrowIfCancellationRequested();

        try
        {
            using var fs = new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 8192,
                FileOptions.RandomAccess);

            if (fs.Length < 128)
            {
                return null;
            }

            var header = new byte[128];
            if (!ReadExact(fs, 0, header))
            {
                return null;
            }

            // 1. Fujifilm RAF
            if (IsFujifilmRaf(header))
            {
                var raf = TryExtractRaf(fs, header);
                if (raf is not null)
                {
                    return raf;
                }
            }

            // 2. Canon CR3 (ISO-BMFF)
            if (IsIsoBmff(header))
            {
                var cr3 = TryExtractCr3(fs, ct);
                if (cr3 is not null)
                {
                    return cr3;
                }
            }

            // 3. TIFF-based RAWs (DNG, CR2, NEF, ARW, ORF, RW2, PEF, SRW)
            int? fallbackOrientation = null;
            (long Offset, int Length) bestCandidate = (0, 0);

            if (TryParseTiffHeader(header, out var littleEndian, out var firstIfdOffset))
            {
                (bestCandidate, fallbackOrientation) = ParseTiffIfds(fs, littleEndian, firstIfdOffset, ct);
                if (bestCandidate.Length >= GoodJpegCandidateBytes)
                {
                    var bytes = ReadJpegSlice(fs, bestCandidate.Offset, bestCandidate.Length);
                    if (bytes is not null)
                    {
                        return new RawPreviewResult(bytes, fallbackOrientation);
                    }
                }
            }

            // 4. Universal embedded-JPEG fallback scan (within first 10 MB)
            var scanned = ScanLargestEmbeddedJpeg(fs, ct);
            if (scanned is not null && scanned.Length > bestCandidate.Length)
            {
                return new RawPreviewResult(scanned, fallbackOrientation);
            }

            if (bestCandidate.Length >= MinJpegCandidateBytes)
            {
                var bytes = ReadJpegSlice(fs, bestCandidate.Offset, bestCandidate.Length);
                if (bytes is not null)
                {
                    return new RawPreviewResult(bytes, fallbackOrientation);
                }
            }

            return null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private static bool IsFujifilmRaf(ReadOnlySpan<byte> header) =>
        header.Length >= 96 && header[..16].SequenceEqual("FUJIFILMCCD-RAW "u8);

    private static RawPreviewResult? TryExtractRaf(FileStream fs, ReadOnlySpan<byte> header)
    {
        var jpegOffset = BinaryPrimitives.ReadUInt32BigEndian(header[84..88]);
        var jpegLength = BinaryPrimitives.ReadUInt32BigEndian(header[88..92]);
        if (jpegLength < 512 || jpegLength > 64 * 1024 * 1024)
        {
            return null;
        }

        var bytes = ReadJpegSlice(fs, jpegOffset, (int)jpegLength);
        return bytes is not null ? new RawPreviewResult(bytes, null) : null;
    }

    private static bool IsIsoBmff(ReadOnlySpan<byte> header) =>
        header.Length >= 12 && header[4..8].SequenceEqual("ftyp"u8);

    private static RawPreviewResult? TryExtractCr3(FileStream fs, CancellationToken ct)
    {
        int? orientation = null;
        byte[]? bestJpeg = null;

        void WalkBoxes(long start, long end, int depth)
        {
            if (depth > 5) return;
            var pos = start;
            Span<byte> boxHdr = stackalloc byte[16];

            while (pos + 8 <= end)
            {
                ct.ThrowIfCancellationRequested();
                if (!ReadExact(fs, pos, boxHdr[..8])) break;

                var size32 = BinaryPrimitives.ReadUInt32BigEndian(boxHdr[..4]);
                var type = Encoding.ASCII.GetString(boxHdr[4..8]);
                long headerLen = 8;
                long boxSize = size32;

                if (size32 == 1 && pos + 16 <= end)
                {
                    if (!ReadExact(fs, pos + 8, boxHdr[8..16])) break;
                    boxSize = (long)BinaryPrimitives.ReadUInt64BigEndian(boxHdr[8..16]);
                    headerLen = 16;
                }
                else if (size32 == 0)
                {
                    boxSize = end - pos;
                }

                if (boxSize < headerLen || pos + boxSize > end)
                {
                    break;
                }

                var payloadStart = pos + headerLen;
                var payloadEnd = pos + boxSize;

                if (type is "moov" or "trak" or "mdia")
                {
                    WalkBoxes(payloadStart, payloadEnd, depth + 1);
                }
                else if (type == "uuid" && payloadEnd - payloadStart > 16)
                {
                    // Canon uuid boxes hold nested boxes starting after the 16-byte UUID.
                    WalkBoxes(payloadStart + 16, payloadEnd, depth + 1);
                }
                else if (type == "PRVW" && payloadEnd - payloadStart > 64)
                {
                    var len = (int)Math.Min(payloadEnd - payloadStart, 32 * 1024 * 1024);
                    var buf = new byte[len];
                    if (ReadExact(fs, payloadStart, buf))
                    {
                        var soi = FindJpegStart(buf);
                        if (soi >= 0)
                        {
                            var slice = buf[soi..];
                            if (bestJpeg is null || slice.Length > bestJpeg.Length)
                            {
                                bestJpeg = slice;
                            }
                        }
                    }
                }
                else if (type == "CMT1" && payloadEnd - payloadStart >= 8)
                {
                    var tiffBuf = new byte[(int)Math.Min(payloadEnd - payloadStart, 65536)];
                    if (ReadExact(fs, payloadStart, tiffBuf) &&
                        TryParseTiffHeader(tiffBuf, out var le, out var ifdOff))
                    {
                        using var ms = new MemoryStream(tiffBuf, writable: false);
                        var (_, orient) = ParseTiffIfds(ms, le, ifdOff, ct);
                        orientation ??= orient;
                    }
                }

                pos += boxSize;
            }
        }

        WalkBoxes(0, fs.Length, 0);
        return bestJpeg is not null ? new RawPreviewResult(bestJpeg, orientation) : null;
    }

    private static bool TryParseTiffHeader(ReadOnlySpan<byte> header, out bool littleEndian, out uint firstIfdOffset)
    {
        littleEndian = false;
        firstIfdOffset = 0;
        if (header.Length < 8)
        {
            return false;
        }

        if (header[0] == (byte)'I' && header[1] == (byte)'I')
        {
            littleEndian = true;
        }
        else if (header[0] == (byte)'M' && header[1] == (byte)'M')
        {
            littleEndian = false;
        }
        else
        {
            return false;
        }

        var magic = ReadU16(header[2..4], littleEndian);
        // Standard TIFF (42), Olympus ORF (0x4F52), Panasonic RW2 (0x0055)
        if (magic is not (42 or 0x4F52 or 0x0055))
        {
            return false;
        }

        firstIfdOffset = ReadU32(header[4..8], littleEndian);
        return firstIfdOffset >= 8;
    }

    private static ((long Offset, int Length) BestCandidate, int? Orientation) ParseTiffIfds(
        Stream stream,
        bool littleEndian,
        uint firstIfdOffset,
        CancellationToken ct)
    {
        var visited = new HashSet<long>();
        var queue = new Queue<long>();
        queue.Enqueue(firstIfdOffset);

        int? orientation = null;
        (long Offset, int Length) best = (0, 0);
        var ifdCount = 0;

        Span<byte> countBuf = stackalloc byte[2];
        Span<byte> nextBuf = stackalloc byte[4];

        while (queue.Count > 0 && ifdCount < 32)
        {
            ct.ThrowIfCancellationRequested();
            var ifdOffset = queue.Dequeue();
            if (ifdOffset <= 0 || ifdOffset + 2 > stream.Length || !visited.Add(ifdOffset))
            {
                continue;
            }

            ifdCount++;
            if (!ReadExact(stream, ifdOffset, countBuf))
            {
                continue;
            }

            var entryCount = ReadU16(countBuf, littleEndian);
            if (entryCount > 512 || ifdOffset + 2 + entryCount * 12L > stream.Length)
            {
                continue;
            }

            var entriesBuf = new byte[entryCount * 12];
            if (!ReadExact(stream, ifdOffset + 2, entriesBuf))
            {
                continue;
            }

            uint? jpegOffset = null;
            uint? jpegLength = null;
            uint? stripOffset = null;
            uint? stripLength = null;
            ushort? compression = null;

            for (var i = 0; i < entryCount; i++)
            {
                var entry = entriesBuf.AsSpan(i * 12, 12);
                var tag = ReadU16(entry[..2], littleEndian);
                var type = ReadU16(entry[2..4], littleEndian);
                var count = ReadU32(entry[4..8], littleEndian);
                var valRaw = entry[8..12];

                switch (tag)
                {
                    case 0x0112: // Orientation
                        orientation ??= (int)ReadInlineScalar(valRaw, type, littleEndian);
                        break;
                    case 0x0103: // Compression
                        compression = (ushort)ReadInlineScalar(valRaw, type, littleEndian);
                        break;
                    case 0x0201: // JPEGInterchangeFormat
                        jpegOffset = ReadInlineScalar(valRaw, type, littleEndian);
                        break;
                    case 0x0202: // JPEGInterchangeFormatLength
                        jpegLength = ReadInlineScalar(valRaw, type, littleEndian);
                        break;
                    case 0x0111 when count == 1: // StripOffsets
                        stripOffset = ReadInlineScalar(valRaw, type, littleEndian);
                        break;
                    case 0x0117 when count == 1: // StripByteCounts
                        stripLength = ReadInlineScalar(valRaw, type, littleEndian);
                        break;
                    case 0x014A: // SubIFDs
                    case 0x8769: // ExifIFD
                        ReadIfdPointerList(stream, valRaw, type, count, littleEndian, queue);
                        break;
                }
            }

            ConsiderCandidate(stream, jpegOffset, jpegLength, ref best);
            if (compression is 6 or 7 || (stripOffset.HasValue && stripLength is > MinJpegCandidateBytes))
            {
                ConsiderCandidate(stream, stripOffset, stripLength, ref best);
            }

            var nextPos = ifdOffset + 2 + entryCount * 12L;
            if (nextPos + 4 <= stream.Length && ReadExact(stream, nextPos, nextBuf))
            {
                var nextIfd = ReadU32(nextBuf, littleEndian);
                if (nextIfd > 0)
                {
                    queue.Enqueue(nextIfd);
                }
            }
        }

        return (best, orientation);
    }

    private static void ReadIfdPointerList(
        Stream stream,
        ReadOnlySpan<byte> valRaw,
        ushort type,
        uint count,
        bool littleEndian,
        Queue<long> queue)
    {
        if (count == 0 || count > 16)
        {
            return;
        }

        if (count == 1)
        {
            var ptr = ReadInlineScalar(valRaw, type, littleEndian);
            if (ptr > 0) queue.Enqueue(ptr);
            return;
        }

        var arrayOffset = ReadU32(valRaw, littleEndian);
        var byteSize = (int)count * 4;
        if (arrayOffset == 0 || arrayOffset + byteSize > stream.Length)
        {
            return;
        }

        var buf = new byte[byteSize];
        if (!ReadExact(stream, arrayOffset, buf))
        {
            return;
        }

        for (var i = 0; i < count; i++)
        {
            var ptr = ReadU32(buf.AsSpan(i * 4, 4), littleEndian);
            if (ptr > 0) queue.Enqueue(ptr);
        }
    }

    private static void ConsiderCandidate(
        Stream stream,
        uint? offset,
        uint? length,
        ref (long Offset, int Length) best)
    {
        if (!offset.HasValue || !length.HasValue)
        {
            return;
        }

        var off = (long)offset.Value;
        var len = (int)Math.Min(length.Value, int.MaxValue);
        if (len < MinJpegCandidateBytes || len <= best.Length || off + len > stream.Length)
        {
            return;
        }

        Span<byte> magic = stackalloc byte[3];
        if (ReadExact(stream, off, magic) && magic[0] == 0xFF && magic[1] == 0xD8 && magic[2] == 0xFF)
        {
            best = (off, len);
        }
    }

    private static byte[]? ScanLargestEmbeddedJpeg(FileStream fs, CancellationToken ct)
    {
        var scanLen = (int)Math.Min(fs.Length, MaxScanBytes);
        var buf = new byte[scanLen];
        if (!ReadExact(fs, 0, buf))
        {
            return null;
        }

        var bestStart = -1;
        var bestLen = 0;

        for (var i = 0; i <= buf.Length - 4; i++)
        {
            if (i % 65536 == 0) ct.ThrowIfCancellationRequested();

            if (buf[i] == 0xFF && buf[i + 1] == 0xD8 && buf[i + 2] == 0xFF &&
                buf[i + 3] is 0xE0 or 0xE1 or 0xDB or 0xC0 or 0xC4)
            {
                // Find matching EOI FF D9
                var end = -1;
                for (var j = i + 4; j < buf.Length - 1; j++)
                {
                    if (buf[j] == 0xFF && buf[j + 1] == 0xD9)
                    {
                        end = j + 2;
                        break;
                    }
                }

                if (end > 0)
                {
                    var len = end - i;
                    if (len >= GoodJpegCandidateBytes && len > bestLen)
                    {
                        bestStart = i;
                        bestLen = len;
                    }
                    i = end - 1;
                }
            }
        }

        return bestStart >= 0 ? buf[bestStart..(bestStart + bestLen)] : null;
    }

    private static byte[]? ReadJpegSlice(Stream stream, long offset, int length)
    {
        if (offset < 0 || length < 512 || offset + length > stream.Length)
        {
            return null;
        }

        var bytes = new byte[length];
        if (!ReadExact(stream, offset, bytes))
        {
            return null;
        }

        return bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF
            ? bytes
            : null;
    }

    private static int FindJpegStart(ReadOnlySpan<byte> buf)
    {
        for (var i = 0; i <= buf.Length - 3; i++)
        {
            if (buf[i] == 0xFF && buf[i + 1] == 0xD8 && buf[i + 2] == 0xFF)
            {
                return i;
            }
        }
        return -1;
    }

    private static bool ReadExact(Stream stream, long offset, Span<byte> dest)
    {
        stream.Position = offset;
        var total = 0;
        while (total < dest.Length)
        {
            var read = stream.Read(dest[total..]);
            if (read <= 0) return false;
            total += read;
        }
        return true;
    }

    private static ushort ReadU16(ReadOnlySpan<byte> span, bool littleEndian) =>
        littleEndian ? BinaryPrimitives.ReadUInt16LittleEndian(span) : BinaryPrimitives.ReadUInt16BigEndian(span);

    private static uint ReadU32(ReadOnlySpan<byte> span, bool littleEndian) =>
        littleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(span) : BinaryPrimitives.ReadUInt32BigEndian(span);

    private static uint ReadInlineScalar(ReadOnlySpan<byte> valRaw, ushort type, bool littleEndian) =>
        type == 3 ? ReadU16(valRaw[..2], littleEndian) : ReadU32(valRaw, littleEndian);
}
