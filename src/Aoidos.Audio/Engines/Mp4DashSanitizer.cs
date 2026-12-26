using System.Buffers.Binary;

namespace Aoidos.Audio.Engines;

/// <summary>
/// Pure-C# ISO BMFF (MP4/M4A) container sanitizer for YouTube DASH audio streams (itag 140/139/141).
///
/// Windows Media Foundation's MP4 source (mfmp4srcsnk.dll) has a known bug with fragmented MP4 files
/// (ftypdash / moov+mvex + moof/mdat) that contain an edit list box (edts/elst) inside moov -> trak:
/// IMFSourceReader::ReadSample immediately returns MF_SOURCE_READERF_ENDOFSTREAM (0 bytes).
///
/// Neutralizing the 4-byte "edts" FourCC to "free" in-place makes Media Foundation skip the edit list
/// with zero byte shifts, zero re-encoding, and zero external ffmpeg dependency, preserving all
/// sidx/moof/mdat offsets and full seeking support.
/// </summary>
public static class Mp4DashSanitizer
{
    private const uint BoxFtyp = 0x66747970; // "ftyp"
    private const uint BoxMoov = 0x6D6F6F76; // "moov"
    private const uint BoxMvex = 0x6D766578; // "mvex"
    private const uint BoxTrak = 0x7472616B; // "trak"
    private const uint BoxEdts = 0x65647473; // "edts"

    private static ReadOnlySpan<byte> FreeFourCc => "free"u8;

    /// <summary>
    /// Inspects an MP4/M4A file header read-only and, if it is a fragmented MP4 (moov contains mvex)
    /// with one or more trak -> edts boxes, replaces each "edts" FourCC with "free" in-place.
    /// Returns true if at least one edts box was neutralized.
    /// </summary>
    public static bool NeutralizeFragmentedEditLists(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return false;

        try
        {
            List<long>? edtsFourCcOffsets = null;

            using (var readStream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                edtsFourCcOffsets = FindFragmentedEditListOffsets(readStream);
            }

            if (edtsFourCcOffsets is null || edtsFourCcOffsets.Count == 0)
                return false;

            using (var writeStream = new FileStream(filePath, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
            {
                foreach (var offset in edtsFourCcOffsets)
                {
                    writeStream.Position = offset;
                    writeStream.Write(FreeFourCc);
                }
                writeStream.Flush(flushToDisk: false);
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    private static List<long>? FindFragmentedEditListOffsets(FileStream fs)
    {
        long fileLen = fs.Length;
        if (fileLen < 16)
            return null;

        Span<byte> header = stackalloc byte[8];
        if (!TryReadExact(fs, 0, header))
            return null;

        if (BinaryPrimitives.ReadUInt32BigEndian(header[4..8]) != BoxFtyp)
            return null;

        // Walk top-level boxes until we locate "moov"
        long pos = 0;
        long moovContentStart = -1;
        long moovEnd = -1;

        while (pos + 8 <= fileLen)
        {
            if (!TryReadBoxHeader(fs, pos, fileLen, out uint boxType, out long contentStart, out long boxEnd))
                break;

            if (boxType == BoxMoov)
            {
                moovContentStart = contentStart;
                moovEnd = boxEnd;
                break;
            }

            pos = boxEnd;
        }

        if (moovContentStart < 0 || moovEnd <= moovContentStart)
            return null;

        // Scan direct children of moov: check for mvex (fragmented MP4) and collect trak ranges
        bool hasMvex = false;
        var traks = new List<(long ContentStart, long End)>(2);

        pos = moovContentStart;
        while (pos + 8 <= moovEnd)
        {
            if (!TryReadBoxHeader(fs, pos, moovEnd, out uint childType, out long childContentStart, out long childEnd))
                break;

            if (childType == BoxMvex)
                hasMvex = true;
            else if (childType == BoxTrak)
                traks.Add((childContentStart, childEnd));

            pos = childEnd;
        }

        if (!hasMvex || traks.Count == 0)
            return null;

        // Locate any direct child "edts" box inside each trak
        List<long>? edtsOffsets = null;
        foreach (var (trakStart, trakEnd) in traks)
        {
            pos = trakStart;
            while (pos + 8 <= trakEnd)
            {
                if (!TryReadBoxHeader(fs, pos, trakEnd, out uint childType, out _, out long childEnd))
                    break;

                if (childType == BoxEdts)
                {
                    edtsOffsets ??= new List<long>(1);
                    edtsOffsets.Add(pos + 4);
                }

                pos = childEnd;
            }
        }

        return edtsOffsets;
    }

    private static bool TryReadBoxHeader(
        FileStream fs,
        long boxStart,
        long containerEnd,
        out uint boxType,
        out long contentStart,
        out long boxEnd)
    {
        boxType = 0;
        contentStart = 0;
        boxEnd = 0;

        if (boxStart + 8 > containerEnd)
            return false;

        Span<byte> buf = stackalloc byte[8];
        if (!TryReadExact(fs, boxStart, buf))
            return false;

        uint size32 = BinaryPrimitives.ReadUInt32BigEndian(buf[..4]);
        boxType = BinaryPrimitives.ReadUInt32BigEndian(buf[4..8]);

        long boxSize;
        if (size32 == 0)
        {
            boxSize = containerEnd - boxStart;
            contentStart = boxStart + 8;
        }
        else if (size32 == 1)
        {
            if (boxStart + 16 > containerEnd || !TryReadExact(fs, boxStart + 8, buf))
                return false;

            ulong size64 = BinaryPrimitives.ReadUInt64BigEndian(buf);
            if (size64 < 16 || size64 > (ulong)(containerEnd - boxStart))
                return false;

            boxSize = (long)size64;
            contentStart = boxStart + 16;
        }
        else if (size32 < 8)
        {
            return false;
        }
        else
        {
            boxSize = size32;
            contentStart = boxStart + 8;
        }

        boxEnd = boxStart + boxSize;
        return boxEnd <= containerEnd && boxEnd > boxStart;
    }

    private static bool TryReadExact(FileStream fs, long offset, Span<byte> destination)
    {
        fs.Position = offset;
        int totalRead = 0;
        while (totalRead < destination.Length)
        {
            int read = fs.Read(destination[totalRead..]);
            if (read <= 0)
                return false;
            totalRead += read;
        }
        return true;
    }
}
