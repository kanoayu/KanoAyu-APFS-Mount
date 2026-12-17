using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using KanoAyuApfsMount.Core.Structs;

namespace KanoAyuApfsMount.Core.Parser;

/// <summary>
/// macOS 透過圧縮 (UF_COMPRESSED / com.apple.decmpfs) の展開デコーダー (Zlib & LZVN)
/// </summary>
public static class DecmpfsDecompressor
{
    private const uint TypeZlibInline = 3;
    private const uint TypeZlibRsrc = 4;
    private const uint TypeLzvnInline = 7;
    private const uint TypeLzvnRsrc = 8;
    private const int MaxDecompressedBytes = 128 * 1024 * 1024;

    /// <summary>
    /// decmpfs ヘッダーから展開後の元ファイルサイズを取得する
    /// </summary>
    public static bool TryReadUncompressedSize(ReadOnlySpan<byte> decmpfsData, out ulong size)
    {
        size = 0;

        if (decmpfsData.Length < 16)
        {
            return false;
        }

        uint magic = BinaryPrimitives.ReadUInt32LittleEndian(decmpfsData.Slice(0, 4));
        if (magic != ApfsConstants.MagicDecmpfs)
        {
            return false;
        }

        size = BinaryPrimitives.ReadUInt64LittleEndian(decmpfsData.Slice(8, 8));
        return true;
    }

    /// <summary>
    /// com.apple.decmpfs および必要に応じて com.apple.ResourceFork からデータを展開する
    /// </summary>
    public static byte[]? Decompress(ReadOnlySpan<byte> decmpfsData, ReadOnlySpan<byte> resourceForkData)
    {
        if (!TryReadUncompressedSize(decmpfsData, out ulong expectedSize))
        {
            return null;
        }

        if (expectedSize > MaxDecompressedBytes)
        {
            return null;
        }

        uint compType = BinaryPrimitives.ReadUInt32LittleEndian(decmpfsData.Slice(4, 4));
        int outLen = (int)expectedSize;

        return compType switch
        {
            TypeZlibInline => DecodeZlibInline(decmpfsData.Slice(16), outLen),
            TypeZlibRsrc => DecodeZlibResourceFork(resourceForkData, outLen),
            TypeLzvnInline => DecodeLzvnInline(decmpfsData.Slice(16), outLen),
            TypeLzvnRsrc => DecodeLzvnResourceFork(resourceForkData, outLen),
            _ => null
        };
    }

    private static byte[]? DecodeZlibInline(ReadOnlySpan<byte> payload, int expectedSize)
    {
        if (payload.IsEmpty)
        {
            return [];
        }

        if (payload[0] == 0xFF)
        {
            int copyLen = Math.Min(payload.Length - 1, expectedSize);
            return payload.Slice(1, copyLen).ToArray();
        }

        return DecompressZlibChunk(payload, expectedSize);
    }

    private static byte[]? DecodeZlibResourceFork(ReadOnlySpan<byte> rsrc, int expectedSize)
    {
        if (rsrc.Length < 260)
        {
            return null;
        }

        uint dataOffset = BinaryPrimitives.ReadUInt32BigEndian(rsrc.Slice(0, 4));
        int tableBase = (int)dataOffset + 4;

        if (tableBase + 4 > rsrc.Length)
        {
            return null;
        }

        uint chunkCount = BinaryPrimitives.ReadUInt32LittleEndian(rsrc.Slice(tableBase, 4));
        if (chunkCount == 0 || tableBase + 4 + (chunkCount * 8) > rsrc.Length)
        {
            return null;
        }

        using var output = new MemoryStream(expectedSize);

        for (uint i = 0; i < chunkCount; i++)
        {
            int entryPos = tableBase + 4 + ((int)i * 8);
            uint relOff = BinaryPrimitives.ReadUInt32LittleEndian(rsrc.Slice(entryPos, 4));
            uint chunkSize = BinaryPrimitives.ReadUInt32LittleEndian(rsrc.Slice(entryPos + 4, 4));
            int chunkPos = tableBase + (int)relOff;

            if (chunkPos < 0 || chunkPos + chunkSize > rsrc.Length || chunkSize == 0)
            {
                return null;
            }

            var chunkSpan = rsrc.Slice(chunkPos, (int)chunkSize);
            if (chunkSpan[0] == 0xFF)
            {
                output.Write(chunkSpan.Slice(1));
                continue;
            }

            byte[]? decoded = DecompressZlibChunk(chunkSpan, 65536);
            if (decoded == null)
            {
                return null;
            }

            output.Write(decoded);
        }

        return TrimToLength(output.ToArray(), expectedSize);
    }

    private static byte[]? DecodeLzvnInline(ReadOnlySpan<byte> payload, int expectedSize)
    {
        if (payload.IsEmpty)
        {
            return [];
        }

        if (payload[0] == 0x06)
        {
            int copyLen = Math.Min(payload.Length - 1, expectedSize);
            return payload.Slice(1, copyLen).ToArray();
        }

        byte[] output = new byte[expectedSize];
        int written = DecodeLzvn(payload, output);
        return written >= 0 ? output : null;
    }

    private static byte[]? DecodeLzvnResourceFork(ReadOnlySpan<byte> rsrc, int expectedSize)
    {
        if (rsrc.Length < 8)
        {
            return null;
        }

        uint firstOffset = BinaryPrimitives.ReadUInt32LittleEndian(rsrc.Slice(0, 4));
        if (firstOffset < 4 || firstOffset > rsrc.Length || (firstOffset % 4) != 0)
        {
            return null;
        }

        int numChunks = (int)(firstOffset / 4) - 1;
        if (numChunks <= 0)
        {
            return null;
        }

        using var output = new MemoryStream(expectedSize);
        byte[] chunkOut = new byte[65536];

        for (int i = 0; i < numChunks; i++)
        {
            uint start = BinaryPrimitives.ReadUInt32LittleEndian(rsrc.Slice(i * 4, 4));
            uint end = BinaryPrimitives.ReadUInt32LittleEndian(rsrc.Slice((i + 1) * 4, 4));

            if (end <= start || end > rsrc.Length)
            {
                return null;
            }

            var chunkSpan = rsrc.Slice((int)start, (int)(end - start));
            int remaining = Math.Min(65536, Math.Max(0, expectedSize - (int)output.Length));

            if (chunkSpan[0] == 0x06)
            {
                output.Write(chunkSpan.Slice(1, Math.Min(chunkSpan.Length - 1, remaining)));
                continue;
            }

            int decodedLen = DecodeLzvn(chunkSpan, chunkOut.AsSpan(0, remaining));
            if (decodedLen < 0)
            {
                return null;
            }

            output.Write(chunkOut, 0, decodedLen);
        }

        return TrimToLength(output.ToArray(), expectedSize);
    }

    private static byte[]? DecompressZlibChunk(ReadOnlySpan<byte> compressed, int maxLen)
    {
        try
        {
            using var ms = new MemoryStream(compressed.ToArray());
            using var zlib = new ZLibStream(ms, CompressionMode.Decompress);
            using var outMs = new MemoryStream(Math.Min(maxLen, 65536));
            zlib.CopyTo(outMs);
            return outMs.ToArray();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Apple LZVN 圧縮ストリームをデコードする
    /// </summary>
    public static int DecodeLzvn(ReadOnlySpan<byte> src, Span<byte> dst)
    {
        int srcPos = 0;
        int dstPos = 0;
        int prevDist = 0;

        while (srcPos < src.Length)
        {
            byte op = src[srcPos++];

            if (op == 0x06)
            {
                break;
            }

            if (op == 0x0E || op == 0x16)
            {
                continue;
            }

            if ((op & 0xF0) == 0xE0)
            {
                int litLen = op == 0xE0 ? (srcPos < src.Length ? src[srcPos++] + 16 : -1) : (op & 0x0F);
                if (litLen < 0 || !CopyLiterals(src, ref srcPos, dst, ref dstPos, litLen))
                {
                    return -1;
                }

                continue;
            }

            if ((op & 0xF0) == 0xF0)
            {
                int matchLen = op == 0xF0 ? (srcPos < src.Length ? src[srcPos++] + 16 : -1) : (op & 0x0F);
                if (matchLen < 0 || !CopyMatch(dst, ref dstPos, prevDist, matchLen))
                {
                    return -1;
                }

                continue;
            }

            if (!DecodeCombinedOp(op, src, ref srcPos, dst, ref dstPos, ref prevDist))
            {
                return -1;
            }
        }

        return dstPos;
    }

    private static bool DecodeCombinedOp(
        byte op,
        ReadOnlySpan<byte> src,
        ref int srcPos,
        Span<byte> dst,
        ref int dstPos,
        ref int prevDist)
    {
        int litLen;
        int matchLen;
        int dist;

        if ((op & 0xE0) == 0xA0)
        {
            if (srcPos + 2 > src.Length)
            {
                return false;
            }

            byte b1 = src[srcPos++];
            byte b2 = src[srcPos++];
            litLen = (op >> 3) & 3;
            matchLen = (((op & 7) << 2) | (b1 & 3)) + 3;
            dist = (b1 >> 2) | (b2 << 6);
        }
        else if ((op & 0x07) == 7)
        {
            if (srcPos + 2 > src.Length)
            {
                return false;
            }

            litLen = (op >> 6) & 3;
            matchLen = ((op >> 3) & 7) + 3;
            dist = src[srcPos] | (src[srcPos + 1] << 8);
            srcPos += 2;
        }
        else if ((op & 0x07) == 6)
        {
            litLen = (op >> 6) & 3;
            matchLen = ((op >> 3) & 7) + 3;
            dist = prevDist;
        }
        else
        {
            if (srcPos + 1 > src.Length)
            {
                return false;
            }

            litLen = (op >> 6) & 3;
            matchLen = ((op >> 3) & 7) + 3;
            dist = ((op & 7) << 8) | src[srcPos++];
        }

        prevDist = dist;

        if (!CopyLiterals(src, ref srcPos, dst, ref dstPos, litLen))
        {
            return false;
        }

        return CopyMatch(dst, ref dstPos, dist, matchLen);
    }

    private static bool CopyLiterals(ReadOnlySpan<byte> src, ref int srcPos, Span<byte> dst, ref int dstPos, int count)
    {
        if (srcPos + count > src.Length || dstPos + count > dst.Length)
        {
            return false;
        }

        src.Slice(srcPos, count).CopyTo(dst.Slice(dstPos, count));
        srcPos += count;
        dstPos += count;
        return true;
    }

    private static bool CopyMatch(Span<byte> dst, ref int dstPos, int dist, int matchLen)
    {
        if (dist <= 0 || dist > dstPos || dstPos + matchLen > dst.Length)
        {
            return false;
        }

        for (int i = 0; i < matchLen; i++)
        {
            dst[dstPos] = dst[dstPos - dist];
            dstPos++;
        }

        return true;
    }

    private static byte[] TrimToLength(byte[] data, int expectedSize)
    {
        if (data.Length == expectedSize)
        {
            return data;
        }

        byte[] result = new byte[expectedSize];
        Buffer.BlockCopy(data, 0, result, 0, Math.Min(data.Length, expectedSize));
        return result;
    }
}
