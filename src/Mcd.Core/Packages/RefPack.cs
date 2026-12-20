namespace Mcd.Core.Packages;

/// <summary>
/// Decoder for EA's "internal" (RefPack / QFS) compression, used by game files and
/// some older tools. Mods made with Sims 4 Studio normally use zlib instead.
/// </summary>
public static class RefPack
{
    public static byte[] Decompress(ReadOnlySpan<byte> src)
    {
        if (src.Length < 2 || src[1] != 0xFB)
            throw new InvalidDataException("Not RefPack data (missing 0xFB signature).");

        byte flags = src[0];
        int sizeBytes = (flags & 0x80) != 0 ? 4 : 3;
        int p = 2;
        if ((flags & 0x01) != 0)
            p += sizeBytes;                     // compressed size, not needed
        if (p + sizeBytes > src.Length)
            throw new InvalidDataException("RefPack header is cut short.");
        int size = 0;
        for (int i = 0; i < sizeBytes; i++)
            size = (size << 8) | src[p++];
        if (size < 0 || size > DbpfReader.MaxResourceBytes)
            throw new InvalidDataException("RefPack size is not plausible.");

        var dst = new byte[size];
        int d = 0;
        while (p < src.Length)
        {
            int b0 = src[p++];
            int plain, copy = 0, offset = 0;
            bool end = false;

            if (b0 < 0x80)
            {
                int b1 = Next(src, ref p);
                plain = b0 & 0x03;
                copy = ((b0 & 0x1C) >> 2) + 3;
                offset = ((b0 & 0x60) << 3) + b1 + 1;
            }
            else if (b0 < 0xC0)
            {
                int b1 = Next(src, ref p), b2 = Next(src, ref p);
                plain = (b1 >> 6) & 0x03;
                copy = (b0 & 0x3F) + 4;
                offset = ((b1 & 0x3F) << 8) + b2 + 1;
            }
            else if (b0 < 0xE0)
            {
                int b1 = Next(src, ref p), b2 = Next(src, ref p), b3 = Next(src, ref p);
                plain = b0 & 0x03;
                copy = ((b0 & 0x0C) << 6) + b3 + 5;
                offset = ((b0 & 0x10) << 12) + (b1 << 8) + b2 + 1;
            }
            else if (b0 < 0xFC)
            {
                plain = ((b0 & 0x1F) << 2) + 4;
            }
            else
            {
                plain = b0 & 0x03;
                end = true;
            }

            if (p + plain > src.Length || d + plain > dst.Length)
                throw new InvalidDataException("RefPack data is damaged (literal run out of range).");
            src.Slice(p, plain).CopyTo(dst.AsSpan(d));
            p += plain;
            d += plain;

            if (copy > 0)
            {
                int from = d - offset;
                if (from < 0 || d + copy > dst.Length)
                    throw new InvalidDataException("RefPack data is damaged (back-reference out of range).");
                // Byte by byte: source and destination may overlap (run-length style copies).
                for (int k = 0; k < copy; k++)
                    dst[d++] = dst[from + k];
            }

            if (end)
                break;
        }

        if (d != dst.Length)
            Array.Resize(ref dst, d);
        return dst;
    }

    private static int Next(ReadOnlySpan<byte> src, ref int p)
    {
        if (p >= src.Length)
            throw new InvalidDataException("RefPack data is cut short.");
        return src[p++];
    }
}
