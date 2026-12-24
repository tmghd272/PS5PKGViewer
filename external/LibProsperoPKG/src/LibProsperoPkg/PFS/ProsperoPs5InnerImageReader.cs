// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
//
// ---------------------------------------------------------------------------------------------------
// PS5 nwonly INNER pfs_image.dat READER (the inverse of ProsperoPs5InnerImageAssembler). A data-first
// inner image has NO on-disk block table: it is a raw concatenation of per-file payloads (raw or
// header-stripped Kraken chunks) followed by the Kraken-compressed metadata region. The per-block
// geometry (on-disk offset, compressed/uncompressed sizes, raw-vs-Kraken flag, even/odd split, byte
// shuffle) lives ONLY in the sibling naps_pkg_layout.dat's CblockInfo section.
//
// This reconstructs the uncompressed PFS mount from (inner image bytes + naps bytes) so the standard
// ProsperoPfsReader can walk it. The naps CblockInfo section supplies the per-block decode geometry for
// all file data and the metadata region.
// ---------------------------------------------------------------------------------------------------
#nullable enable
using LibProsperoPkg.PFS.Compression.Oodle;
using LibProsperoPkg.PKG;
using System;
using System.IO;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;

namespace LibProsperoPkg.PFS;

/// <summary>A regular file discovered in a reconstructed inner mount.</summary>
public sealed class ProsperoPs5InnerFileEntry
{
    /// <summary>User-root-relative path (e.g. <c>sce_sys/keystone</c> or <c>application.ps.bundle</c>).</summary>
    public required string Path { get; init; }

    /// <summary>Byte offset of the file's (already decoded) data within the reconstructed mount.</summary>
    public required ulong LogicalOffset { get; init; }

    /// <summary>File size in bytes.</summary>
    public required long Size { get; init; }
}

/// <summary>The reconstructed inner PFS mount plus the offset of its superblock.</summary>
public sealed class ProsperoPs5InnerMountResult
{
    /// <summary>The uncompressed inner PFS mount bytes (walk with <see cref="ProsperoPfsReader"/>).</summary>
    public required byte[] Mount { get; init; }

    /// <summary>
    /// Byte offset of the PFS superblock within <see cref="Mount"/>. A nwonly inner image is data-first,
    /// so the superblock is at the metadata-region base (not offset 0).
    /// </summary>
    public required long SuperblockOffset { get; init; }

    /// <summary>Mount address of <c>Mount[0]</c>; non-zero when only the metadata region was decoded.</summary>
    public long BaseAddress { get; init; }
}

/// <summary>
/// Reconstructs the uncompressed inner PFS mount of a PS5 nwonly package from its data-first
/// <c>pfs_image.dat</c> and the sibling <c>naps_pkg_layout.dat</c>. The result is a plaintext PFS
/// image whose superblock is at the metadata-region base that <see cref="ProsperoPfsReader"/> can walk.
/// </summary>
public static class ProsperoPs5InnerImageReader
{
    private const int Chunk128K = 0x20000;   // even/odd sub-chunk split
    private const long Ublock256K = 0x40000; // one CblockInfo STD covers up to one 256K ublock

    /// <summary>
    /// Reconstructs the uncompressed PFS mount from a data-first inner image and its naps layout. Files
    /// and the metadata region are decoded to their logical offsets; unreferenced inter-file padding is
    /// left zero-filled.
    /// </summary>
    /// <param name="innerImage">The on-disk data-first <c>pfs_image.dat</c> bytes.</param>
    /// <param name="naps">The <c>naps_pkg_layout.dat</c> bytes (its CblockInfo drives the decode).</param>
    /// <param name="mountSize">
    /// The uncompressed mount size (Ndblock·64K). Pass 0 to derive it from the naps: the mount end is the
    /// largest 64K-aligned <c>fidx</c> boundary (trailing typed sentinels are not block-aligned).
    /// </param>
    public static ProsperoPs5InnerMountResult ReconstructMount(
        ReadOnlySpan<byte> innerImage, ReadOnlySpan<byte> naps, long mountSize = 0)
    {
        NapsLayoutDocument doc = ProsperoNapsLayout.Parse(naps);
        IReadOnlyList<NapsCblockInfoEntry> cb = doc.CblockInfos;

        long[] rawOffsets = doc.FileOffsets.Select(f => (long)f.UncompressedOffsetStart).ToArray();
        if (mountSize <= 0)
        {
            // Derive the mount size: the mount end is a 64K-aligned fidx boundary; typed/garbage sentinels
            // are not block-aligned, so the largest block-aligned boundary is Ndblock*64K.
            mountSize = rawOffsets.Where(v => v > 0 && (v & 0xFFFF) == 0).DefaultIfEmpty(0).Max();
        }
        if (mountSize <= 0 || mountSize > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(mountSize), mountSize, "Implausible inner mount size.");

        // fidx = uncompressed file-offset boundaries. Only values inside the mount are real block
        // boundaries; trailing sentinels (huge/typed) are ignored by the min-above-cursor lookup.
        long[] boundaries = rawOffsets
            .Where(v => v > 0 && v <= mountSize)
            .Distinct().OrderBy(v => v).ToArray();

        // The metadata region base (= superblock offset) is the last file-offset boundary below the mount
        // end; the data files occupy everything below it and the metadata PFS is stored above it.
        long metaBase = boundaries.LastOrDefault(v => v < mountSize);

        var mount = new byte[mountSize];
        byte[] innerArr = innerImage.ToArray();

        long onDisk = 0, uncompOff = 0;
        for (int i = 0; i < cb.Count; i++)
        {
            NapsCblockInfoEntry e = cb[i];
            if (e.IsRunBase)
            {
                // On-disk cursor re-anchors at each run: 32K-granular base + the fractional byte offset
                // carried in the following STD's low-15 coffMod bits.
                long frac = (i + 1 < cb.Count && !cb[i + 1].IsRunBase)
                    ? (cb[i + 1].CoffsetStartMod256K & 0x7fff) : 0;
                onDisk = ((long)e.TweakIdxStart << 15) + frac;
                continue;
            }

            long fileEnd = NextBoundary(boundaries, uncompOff, mountSize);
            long uncompLen = Math.Min(Ublock256K, fileEnd - uncompOff);
            if (uncompLen <= 0 || i + 1 >= cb.Count)
                break;

            int evenComp = (int)(e.ClenEvenMinus1 / 2 + 1);
            NapsCblockInfoEntry next = cb[i + 1];
            long thisRel = e.CoffsetStartMod256K;
            long nextRel = next.IsRunBase ? next.CoffsetEndMod256K : next.CoffsetStartMod256K;
            int totalComp = (int)(nextRel - thisRel);
            bool kraken = e.KdePredictor == 2;

            DecodeBlockInto(innerArr, onDisk, totalComp, evenComp, (int)uncompLen, kraken,
                            mount, (int)uncompOff);

            uncompOff += uncompLen;
            onDisk += kraken ? totalComp : uncompLen;
        }

        // Locate the metadata superblock (version 2 + magic 20130315) at a 64K boundary. The metadata PFS
        // sits at the top of the mount, so scan downward and take the highest match; fall back to the
        // fidx-derived base. This is robust to per-package fidx layout differences.
        long superblockOffset = metaBase;
        for (long p = (mountSize - 0x10000) & ~0xFFFFL; p >= 0; p -= 0x10000)
        {
            if (System.Buffers.Binary.BinaryPrimitives.ReadInt64LittleEndian(mount.AsSpan((int)p)) == 2 &&
                System.Buffers.Binary.BinaryPrimitives.ReadInt64LittleEndian(mount.AsSpan((int)p + 8)) == 20130315)
            {
                superblockOffset = p;
                break;
            }
        }

        return new ProsperoPs5InnerMountResult { Mount = mount, SuperblockOffset = superblockOffset };
    }

    /// <summary>
    /// Rebuilds only the metadata region of the mount, which is all a file listing needs. The data region is
    /// left zeroed, so data block layouts that <see cref="ReconstructMount"/> misreads do not affect it.
    /// The metadata cblocks are the last ones before the terminator (one per 256 KiB).
    /// </summary>
    public static ProsperoPs5InnerMountResult ReconstructMetadata(
        Func<long, int, byte[]> readInner, long innerLength, ReadOnlySpan<byte> naps, long mountSize = 0,
        Action<string>? log = null)
    {
        try
        {
            ProsperoPs5InnerMountResult? mapped = ReconstructMapped(readInner, innerLength, naps, mountSize, log);
            if (mapped is not null)
            {
                ReadFileTree(mapped.Mount, mapped.SuperblockOffset, mapped.BaseAddress);
                return mapped;
            }
        }
        catch (Exception ex)
        {
            log?.Invoke($"block map not usable: {ex.Message}");
        }

        // Package tools differ in how they pad the layout. Try the layout's own index first and keep the
        // result only if the file table parses; otherwise take the blocks by position.
        try
        {
            ProsperoPs5InnerMountResult indexed =
                ReconstructMetadata(readInner, innerLength, naps, mountSize, useIndex: true, log);
            ReadFileTree(indexed.Mount, indexed.SuperblockOffset, indexed.BaseAddress);
            return indexed;
        }
        catch (Exception ex)
        {
            log?.Invoke($"indexed layout not usable: {ex.Message}");
        }

        return ReconstructMetadata(readInner, innerLength, naps, mountSize, useIndex: false, log);
    }

    private static ProsperoPs5InnerMountResult ReconstructMetadata(
        Func<long, int, byte[]> readInner, long innerLength, ReadOnlySpan<byte> naps, long mountSize,
        bool useIndex, Action<string>? log)
    {
        NapsLayoutDocument doc = ProsperoNapsLayout.Parse(naps);
        IReadOnlyList<NapsCblockInfoEntry> cb = doc.CblockInfos;

        long[] rawOffsets = doc.FileOffsets.Select(f => (long)f.UncompressedOffsetStart).ToArray();
        if (mountSize <= 0)
            mountSize = rawOffsets.Where(v => v > 0 && (v & 0xFFFF) == 0).DefaultIfEmpty(0).Max();
        if (mountSize <= 0)
            throw new ArgumentOutOfRangeException(nameof(mountSize), mountSize, "Implausible inner mount size.");

        long metaBase = rawOffsets.Where(v => v > 0 && v < mountSize).DefaultIfEmpty(0).Max();
        int blocks = (int)((mountSize - metaBase + Ublock256K - 1) / Ublock256K);

        log?.Invoke($"mount=0x{mountSize:X} meta=0x{metaBase:X} inner=0x{innerLength:X} cblocks={cb.Count} metaBlocks={blocks}");
        var mount = new byte[mountSize - metaBase];

        // Preferred: the layout's own index says which cblock starts the metadata. Accepted only if the
        // resulting position agrees with the offset recorded in that cblock.
        int[]? picked = null;
        long onDisk = 0;
        if (useIndex && TryReadAlignedLayout(naps, out var aligned, out var u2c))
        {
            long ublock = metaBase / Ublock256K;
            if (ublock / 8 < u2c.Count)
            {
                int at = (int)u2c[(int)(ublock / 8)].StartCblockInfoIndex[(int)(ublock % 8)];
                int run = at;
                while (run >= 0 && run < aligned.Count && !aligned[run].IsRunBase)
                    run--;
                if (at < aligned.Count && run >= 0 && run < at)
                {
                    long position = ((long)aligned[run].TweakIdxStart << 15) + (aligned[run + 1].CoffsetStartMod256K & 0x7fff);
                    for (int k = run + 1; k < at; k++)
                        if (!aligned[k].IsRunBase)
                            position += StoredSize(aligned, k) % Ublock256K;

                    var entries = Enumerable.Range(at, aligned.Count - 1 - at)
                        .Where(i => !aligned[i].IsRunBase).Take(blocks).ToArray();
                    if (entries.Length == blocks && position % Ublock256K == aligned[at].CoffsetStartMod256K)
                    {
                        cb = aligned;
                        picked = entries;
                        onDisk = position;
                    }
                }
            }
        }
        log?.Invoke($"layout={(picked is null ? "fallback" : "indexed")}");

        if (picked is null)
        {
            // Non run-base entries in order; the last one is the terminator.
            var std = Enumerable.Range(0, cb.Count).Where(i => !cb[i].IsRunBase).ToList();
            int first = std.Count - 1 - blocks;
            if (first < 0)
                throw new InvalidOperationException("Too few cblocks for the metadata region.");
            picked = std.Skip(first).Take(blocks).ToArray();

            int baseIndex = std[first];
            while (baseIndex >= 0 && !cb[baseIndex].IsRunBase)
                baseIndex--;
            if (baseIndex >= 0)
            {
                onDisk = ((long)cb[baseIndex].TweakIdxStart << 15) + (cb[baseIndex + 1].CoffsetStartMod256K & 0x7fff);
                for (int k = baseIndex + 1; k < std[first]; k++) // earlier blocks sharing the same run
                    if (!cb[k].IsRunBase)
                        onDisk += StoredSize(cb, k) % Ublock256K;
            }
            else
            {
                // No run base: the file table sits at the end of the inner image.
                long total = picked.Sum(i => StoredSize(cb, i));
                onDisk = cb[picked[0]].CoffsetStartMod256K;
                while (onDisk + Ublock256K + total <= innerLength)
                    onDisk += Ublock256K;
            }
        }

        // Metadata is stored at the end of the inner image, so read only from here on.
        long tailStart = onDisk;
        if (tailStart < 0 || tailStart >= innerLength)
            throw new InvalidOperationException("Metadata lies outside the inner image.");
        byte[] innerArr = readInner(tailStart, (int)Math.Min(innerLength - tailStart, 64 << 20));
        onDisk = 0;
        for (int n = 0; n < blocks; n++)
        {
            int i = picked[n];
            NapsCblockInfoEntry e = cb[i], next = cb[i + 1];
            long nextRel = next.IsRunBase ? next.CoffsetEndMod256K : next.CoffsetStartMod256K;
            int totalComp = (int)((nextRel - e.CoffsetStartMod256K) & 0x3FFFF);
            long uncompOff = n * Ublock256K;
            int uncompLen = (int)Math.Min(Ublock256K, mountSize - metaBase - uncompOff);
            if (totalComp == 0)
                totalComp = uncompLen; // a raw 256 KiB block wraps to zero
            // The predictor does not say whether a block is compressed (real packages use 0, 2 and 3): the size does.
            bool kraken = totalComp < uncompLen && e.KdePredictor != 4;
            log?.Invoke($"meta {n}: cb[{i}] disk=0x{tailStart + onDisk:X} comp=0x{totalComp:X} len=0x{uncompLen:X} kraken={kraken} s=0x{e.CoffsetStartMod256K:X} even={e.ClenEvenMinus1} kde={e.KdePredictor}");

            if (kraken)
                DecodeMetadataBlock(innerArr, onDisk, totalComp, (int)(e.ClenEvenMinus1 / 2 + 1),
                                    mount.AsSpan((int)uncompOff, uncompLen), mountSize, log);
            else
                DecodeBlockInto(innerArr, onDisk, totalComp, 0, uncompLen, false, mount, (int)uncompOff);
            onDisk += totalComp; // blocks are stored back to back
        }

        return new ProsperoPs5InnerMountResult { Mount = mount, SuperblockOffset = 0, BaseAddress = metaBase };
    }

    /// <summary>One block of up to 256 KiB: where it is stored and how it was compressed.</summary>
    public readonly record struct InnerBlock(long Offset, int StoredSize, int FirstChunkSize, int Flags);

    /// <summary>
    /// Maps each 256 KiB piece of the mount (keyed by its logical offset) to its stored block, as recorded
    /// in the layout. Returns null if the layout does not read consistently.
    /// </summary>
    public static IReadOnlyDictionary<long, InnerBlock>? MapBlocks(ReadOnlySpan<byte> naps, long innerLength)
    {
        if (!TryReadAlignedLayout(naps, out var cb, out var u2c)
            || ProsperoNapsLayout.DecodeHeader(naps).NumShufflePatterns != 0)
            return null;

        int ublocks = ProsperoNapsLayout.DecodeHeader(naps).NumUBlocks;
        var first = new List<int>(ublocks);
        for (int i = 0; i < ublocks && i / 8 < u2c.Count; i++)
        {
            int value = (int)u2c[i / 8].StartCblockInfoIndex[i % 8];
            while (i % 8 != 0 && value < first[i - 1])
                value += 256;
            first.Add(value);
        }

        var map = new Dictionary<long, InnerBlock>();
        long disk = 0;
        int ublock = 0;
        for (int i = 0; i < cb.Count - 1; i++)
        {
            NapsCblockInfoEntry e = cb[i];
            if (e.IsRunBase)
            {
                long runBase = (long)e.TweakIdxStart << 15;
                disk = runBase + ((cb[i + 1].CoffsetStartMod256K - runBase) & 0x3FFFF);
                continue;
            }

            while (ublock + 1 < first.Count && first[ublock + 1] <= i)
                ublock++;
            ulong bits = BinaryPrimitives.ReadUInt64LittleEndian(e.Raw);
            long logical = (long)ublock * Ublock256K + (long)((bits >> 20) & 0x3FFFF);
            int stored = (int)StoredSize(cb, i);
            if (disk % Ublock256K != e.CoffsetStartMod256K)
                return null;
            if (disk + stored <= innerLength)
                map[logical] = new InnerBlock(disk, stored, (int)((bits >> 38) & 0x1FFFF) + 1,
                    e.KdePredictor | (e.ShuffleIdx << 4));
            disk += stored;
        }
        return map;
    }

    /// <summary>True if every block of the file is present in the map.</summary>
    public static bool CanRead(IReadOnlyDictionary<long, InnerBlock> map, long logicalOffset, long size)
    {
        for (long done = 0; done < size; done += Ublock256K)
            if (!map.ContainsKey(logicalOffset + done))
                return false;
        return true;
    }

    /// <summary>Decompresses one file into <paramref name="output"/>.</summary>
    public static void ReadFile(
        IReadOnlyDictionary<long, InnerBlock> map, Func<long, int, byte[]> readInner,
        long logicalOffset, long size, Stream output)
    {
        var plain = new byte[Ublock256K];
        for (long done = 0; done < size; done += Ublock256K)
        {
            if (!map.TryGetValue(logicalOffset + done, out InnerBlock block))
                throw new InvalidDataException("A block of this file is missing from the package layout.");
            int length = (int)Math.Min(Ublock256K, size - done);
            byte[] stored = readInner(block.Offset, block.StoredSize);
            if (block.StoredSize == length)
                output.Write(stored, 0, length);
            else if (block.StoredSize < length
                     && KrakenDecoder.DecodeBlock(stored, block.Flags,
                         length > Chunk128K ? block.FirstChunkSize : 0, plain.AsSpan(0, length))
                        == KrakenDecodeStatus.Success)
                output.Write(plain, 0, length);
            else
                throw new InvalidDataException("A block of this file could not be decompressed.");
        }
    }

    // The metadata region rebuilt from the block map.
    private static ProsperoPs5InnerMountResult? ReconstructMapped(
        Func<long, int, byte[]> readInner, long innerLength, ReadOnlySpan<byte> naps, long mountSize,
        Action<string>? log)
    {
        var map = MapBlocks(naps, innerLength);
        if (map is null)
            return null;
        NapsLayoutCounts counts = ProsperoNapsLayout.DecodeHeader(naps);
        int fidx = (int)((16 + (long)counts.NumOuterBlocks * ProsperoNapsLayout.OuterBlockDigestStride + 7) & ~7L);
        var offsets = new List<long>(counts.NumFiles);
        for (int i = 0; i < counts.NumFiles; i++)
            offsets.Add((long)(BinaryPrimitives.ReadUInt64LittleEndian(
                naps.Slice(fidx + i * ProsperoNapsLayout.FileOffsetStride, 8)) & 0xFF_FFFF_FFFF));
        if (mountSize <= 0)
            mountSize = offsets.Where(v => v > 0 && (v & 0xFFFF) == 0).DefaultIfEmpty(0).Max();
        long metaBase = offsets.Where(v => v > 0 && v < mountSize).DefaultIfEmpty(0).Max();
        if (mountSize - metaBase is <= 0 or > 256 << 20)
            return null;

        var mount = new MemoryStream();
        ReadFile(map, readInner, metaBase, mountSize - metaBase, mount);
        log?.Invoke($"mount=0x{mountSize:X} meta=0x{metaBase:X} inner=0x{innerLength:X}");
        return new ProsperoPs5InnerMountResult { Mount = mount.ToArray(), SuperblockOffset = 0, BaseAddress = metaBase };
    }

    private static long StoredSize(IReadOnlyList<NapsCblockInfoEntry> cb, int index)
    {
        NapsCblockInfoEntry next = cb[index + 1];
        long end = next.IsRunBase ? next.CoffsetEndMod256K : next.CoffsetStartMod256K;
        long size = (end - cb[index].CoffsetStartMod256K) & 0x3FFFF;
        return size == 0 ? Ublock256K : size;
    }

    private static bool LooksLikeU2c(ReadOnlySpan<byte> naps, long start, NapsLayoutCounts counts)
    {
        int groups = (counts.NumUBlocks + 7) / 8;
        if (start + (long)groups * ProsperoNapsLayout.U2cStride > naps.Length)
            return false;
        long previous = 0;
        for (int i = 0; i < Math.Min(groups, 64); i++)
        {
            long value = ProsperoNapsLayout.DecodeU2cEntry(naps.Slice(
                (int)start + i * ProsperoNapsLayout.U2cStride, ProsperoNapsLayout.U2cStride)).InfoOffset9BBase;
            // Each group of 8 blocks starts at least 8 entries after the one before and never far beyond.
            if (value < previous || value > previous + (i == 0 ? 16 : 4096) || value >= counts.NumCblockInfo)
                return false;
            previous = value;
        }
        return true;
    }

    // Largest disk position named by the first run bases; a misread section yields absurdly large ones.
    private static long RunBaseSpread(ReadOnlySpan<byte> naps, long start, int count)
    {
        long largest = 0;
        for (int i = 0, seen = 0; i < count && seen < 256; i++)
        {
            NapsCblockInfoEntry e = ProsperoNapsLayout.DecodeCblockInfoEntry(
                naps.Slice((int)start + i * ProsperoNapsLayout.CblockInfoStride, ProsperoNapsLayout.CblockInfoStride));
            if (!e.IsRunBase)
                continue;
            largest = Math.Max(largest, (long)e.TweakIdxStart << 15);
            seen++;
        }
        return largest;
    }

    // Retail-tool packages start every section on an 8-byte boundary and store one fidx entry per file.
    private static bool TryReadAlignedLayout(
        ReadOnlySpan<byte> naps, out List<NapsCblockInfoEntry> cblocks, out List<NapsU2cEntry> u2c)
    {
        cblocks = [];
        u2c = [];
        NapsLayoutCounts counts = ProsperoNapsLayout.DecodeHeader(naps);
        static long Align(long value) => (value + 7) & ~7L;

        long fidx = Align(16 + (long)counts.NumOuterBlocks * ProsperoNapsLayout.OuterBlockDigestStride
            + (long)counts.NumShufflePatterns * ProsperoNapsLayout.ShufflePatternStride);
        // u2c does not always start on an 8-byte boundary. Take the first position where its group bases
        // rise from the start of the CblockInfo section.
        long fidxEnd = fidx + (long)counts.NumFiles * ProsperoNapsLayout.FileOffsetStride;
        long index = Align(fidxEnd);
        foreach (long candidate in new[] { Align(fidxEnd), (fidxEnd + 3) & ~3L, fidxEnd })
            if (LooksLikeU2c(naps, candidate, counts))
            {
                index = candidate;
                break;
            }

        // When the block count is a multiple of 8, packages differ on whether u2c has a spare trailing group,
        // which moves the CblockInfo section. Take the position whose run bases read sensibly.
        int groups = (counts.NumUBlocks + 7) / 8;
        long start = Align(index + (long)groups * ProsperoNapsLayout.U2cStride);
        long padded = Align(index + (long)counts.NumU2cEntries * ProsperoNapsLayout.U2cStride);
        long length = (long)counts.NumCblockInfo * ProsperoNapsLayout.CblockInfoStride;
        if (padded != start && padded + length <= naps.Length
            && RunBaseSpread(naps, padded, counts.NumCblockInfo) < RunBaseSpread(naps, start, counts.NumCblockInfo))
            start = padded;
        if (start + length > naps.Length)
            return false;

        for (int i = 0; i < groups; i++)
            u2c.Add(ProsperoNapsLayout.DecodeU2cEntry(
                naps.Slice((int)index + i * ProsperoNapsLayout.U2cStride, ProsperoNapsLayout.U2cStride)));
        for (int i = 0; i < counts.NumCblockInfo; i++)
            cblocks.Add(ProsperoNapsLayout.DecodeCblockInfoEntry(
                naps.Slice((int)start + i * ProsperoNapsLayout.CblockInfoStride, ProsperoNapsLayout.CblockInfoStride)));
        return cblocks.Count > 1;
    }

    /// <summary>
    /// Parses the reconstructed inner mount's PS5 metadata (superblock + inode table + dirents) and returns
    /// every regular file under <c>uroot</c> with its user-root-relative path, logical offset and size. The
    /// file bytes are <c>mount[LogicalOffset .. LogicalOffset+Size]</c> (already decoded by
    /// <see cref="ReconstructMount"/>). The PS5 inner inode layout (LogicalOffset@0x60, parent@0x6c)
    /// differs from the layout <see cref="ProsperoPfsReader"/> reads, so this does not use it.
    /// </summary>
    public static IReadOnlyList<ProsperoPs5InnerFileEntry> ReadFileTree(byte[] mount, long metaBase, long baseAddress = 0)
    {
        ReadOnlySpan<byte> sb = mount.AsSpan((int)metaBase);
        if (System.Buffers.Binary.BinaryPrimitives.ReadInt64LittleEndian(sb) != 2 ||
            System.Buffers.Binary.BinaryPrimitives.ReadInt64LittleEndian(sb[8..]) != 20130315)
            throw new InvalidOperationException("Inner mount metadata does not start with a PS5 PFS superblock.");

        int blockSize = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(sb[0x20..]);
        int inodeCount = (int)System.Buffers.Binary.BinaryPrimitives.ReadInt64LittleEndian(sb[0x30..]);
        if (blockSize <= 0 || inodeCount <= 0 || inodeCount > 1_000_000)
            throw new InvalidOperationException("Implausible inner metadata superblock (block size / inode count).");

        // Parse the inode table (block 1). PS5 inner inode: Mode@0, Size@8, LogicalOffset@0x60, parent@0x6c.
        long inodeTable = metaBase + blockSize;
        var nodes = new InnerInode[inodeCount];
        for (int i = 0; i < inodeCount; i++)
        {
            // inodes never straddle a block: each block is padded after its last whole record
            int perBlock = blockSize / 0xA8;
            ReadOnlySpan<byte> e = mount.AsSpan((int)(inodeTable + (long)(i / perBlock) * blockSize + i % perBlock * 0xA8), 0xA8);
            nodes[i] = new InnerInode
            {
                Mode = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(e),
                Size = System.Buffers.Binary.BinaryPrimitives.ReadInt64LittleEndian(e[8..]),
                LogicalOffset = System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(e[0x60..]),
            };
        }

        // Walk the directory tree from the super-root (inode 0), collecting files under "uroot".
        var files = new List<ProsperoPs5InnerFileEntry>();
        WalkDir(mount, baseAddress, blockSize, nodes, 0, "", underUroot: false, files, new HashSet<uint>());
        return files;
    }

    private sealed class InnerInode
    {
        public ushort Mode;
        public long Size;
        public ulong LogicalOffset;
        public bool IsDirectory => (Mode & 0x4000) != 0;
    }

    private static void WalkDir(byte[] mount, long baseAddress, int blockSize, InnerInode[] nodes, uint dirInode,
        string path, bool underUroot, List<ProsperoPs5InnerFileEntry> files, HashSet<uint> seen)
    {
        if (dirInode >= nodes.Length || !seen.Add(dirInode))
            return;
        InnerInode dir = nodes[dirInode];
        if (!dir.IsDirectory || dir.Size <= 0)
            return;

        long start = (long)dir.LogicalOffset - baseAddress;
        if (start < 0 || start >= mount.Length)
            return;
        long end = Math.Min(start + dir.Size, mount.Length);
        using var ms = new System.IO.MemoryStream(mount, (int)start, (int)(end - start), writable: false);
        while (ms.Position + 0x10 <= ms.Length)
        {
            long entryPos = ms.Position;
            ProsperoPfsDirent d;
            try { d = ProsperoPfsDirent.ReadFromStream(ms); }
            catch { break; }
            if (d.EntSize <= 0)
            {
                // zero padding up to the end of this block; large directories continue in the next one
                ms.Position = (entryPos / blockSize + 1) * blockSize;
                continue;
            }
            ms.Position = entryPos + d.EntSize;

            string name = d.Name;
            if (string.IsNullOrEmpty(name) || name == "." || name == "..")
                continue;
            if (d.InodeNumber >= nodes.Length)
                continue;

            // The super-root wraps the content under "uroot" (its other children are internal flat-path
            // tables); only files at or below uroot are real package content.
            bool childUnderUroot = underUroot || name == "uroot";
            string childPath = path.Length == 0
                ? (name == "uroot" ? "" : name)
                : path + "/" + name;

            if (d.Type == ProsperoDirentType.Directory)
                WalkDir(mount, baseAddress, blockSize, nodes, d.InodeNumber, childPath, childUnderUroot, files, seen);
            else if (d.Type == ProsperoDirentType.File && underUroot && childPath.Length > 0)
                files.Add(new ProsperoPs5InnerFileEntry
                {
                    Path = childPath,
                    LogicalOffset = nodes[d.InodeNumber].LogicalOffset,
                    Size = nodes[d.InodeNumber].Size,
                });
        }
    }

    private static long NextBoundary(long[] boundaries, long cur, long mountSize)
    {
        foreach (long b in boundaries)
            if (b > cur)
                return b;
        return mountSize;
    }

    // Decode a single block (files + metadata) into the mount at mountOff. Raw blocks copy uncompLen
    // bytes; Kraken blocks decode even (seeded) + odd (seedless, back-referencing even in the same
    // 256K buffer). Unreferenced padding blocks may copy garbage past their real footprint, which is
    // harmless because no inode points into the inter-file padding region.
    // NOTE: the naps records a per-block shuffle predictor, but the data-first payloads (data files and
    // the metadata region) are stored UN-shuffled on disk — decoding them yields the final plaintext
    // directly (applying the de-interleave would corrupt them). A package with genuinely shuffled blocks
    // would need a per-64K-sub-block de-interleave reintroduced here.
    // The chunk mode flags are not stored in the CblockInfo, and a wrong literal mode can still "decode".
    // Real metadata has lower byte entropy than a wrongly decoded one, so keep the lowest.
    private static void DecodeMetadataBlock(
        byte[] inner, long onDisk, int totalComp, int evenComp, Span<byte> destination, long mountSize, Action<string>? log)
    {
        if (onDisk < 0 || totalComp <= 0 || onDisk + totalComp > inner.Length)
        {
            log?.Invoke("   block is outside the inner image");
            return;
        }

        // Each 128 KiB chunk has its own mode, so score and keep the two halves separately. A wrong mode
        // often still "decodes", so prefer the output holding the most well-formed directory entries
        // and inodes, and fall back to the lowest entropy.
        var decoded = new byte[destination.Length];
        int firstLength = Math.Min(destination.Length, Chunk128K);
        (int Valid, double Entropy) bestFirst = (-1, 0), bestSecond = (-1, 0);
        int firstFlags = -1, secondFlags = 0;
        for (int flags = 0; flags < 0x80; flags += (flags & 3) == 3 ? 13 : 1)
        {
            Array.Clear(decoded);
            try
            {
                if (KrakenDecoder.DecodeBlock(inner.AsSpan((int)onDisk, totalComp), flags,
                        destination.Length > Chunk128K ? evenComp : 0, decoded) != KrakenDecodeStatus.Success)
                    continue;
            }
            catch { continue; }

            var score = Score(decoded.AsSpan(0, firstLength), mountSize);
            if (IsBetter(score, bestFirst))
            {
                bestFirst = score;
                firstFlags = flags;
                decoded.AsSpan(0, firstLength).CopyTo(destination);
            }

            score = Score(decoded.AsSpan(firstLength), mountSize);
            if (IsBetter(score, bestSecond))
            {
                bestSecond = score;
                secondFlags = flags;
                decoded.AsSpan(firstLength).CopyTo(destination[firstLength..]);
            }
        }

        log?.Invoke(firstFlags < 0 ? "   no flag combination decoded this block" : $"   flags=0x{firstFlags:X}/0x{secondFlags:X}");
    }

    private static bool IsBetter((int Valid, double Entropy) a, (int Valid, double Entropy) b)
        => a.Valid > b.Valid || (a.Valid == b.Valid && a.Entropy < b.Entropy);

    // Valid = bytes that parse as directory entries or inodes, counted per 64 KiB filesystem block.
    private static (int Valid, double Entropy) Score(ReadOnlySpan<byte> data, long mountSize)
    {
        int valid = 0;
        for (int at = 0; at < data.Length; at += 0x10000)
        {
            var block = data.Slice(at, Math.Min(0x10000, data.Length - at));
            valid += Math.Max(DirentBytes(block), InodeBytes(block, mountSize));
        }
        return (valid, Entropy(data));
    }

    private static int DirentBytes(ReadOnlySpan<byte> block)
    {
        int pos = 0;
        while (pos + 16 <= block.Length)
        {
            uint type = BinaryPrimitives.ReadUInt32LittleEndian(block[(pos + 4)..]);
            int nameLength = BinaryPrimitives.ReadInt32LittleEndian(block[(pos + 8)..]);
            int size = BinaryPrimitives.ReadInt32LittleEndian(block[(pos + 12)..]);
            if (type < 2 || type > 5 || nameLength < 1 || nameLength > 255 ||
                size != ((nameLength + 17 + 7) & ~7) || pos + size > block.Length)
                break;
            var name = block.Slice(pos + 16, nameLength);
            var padding = block[(pos + 16 + nameLength)..(pos + size)];
            if (name.IndexOfAnyInRange((byte)0, (byte)0x1F) >= 0 || padding.IndexOfAnyExcept((byte)0) >= 0)
                break;
            pos += size;
        }
        return pos;
    }

    private static int InodeBytes(ReadOnlySpan<byte> block, long mountSize)
    {
        int valid = 0;
        for (int pos = 0; pos + 0xA8 <= block.Length; pos += 0xA8)
        {
            int kind = BinaryPrimitives.ReadUInt16LittleEndian(block[pos..]) & 0xF000;
            long size = BinaryPrimitives.ReadInt64LittleEndian(block[(pos + 8)..]);
            long offset = BinaryPrimitives.ReadInt64LittleEndian(block[(pos + 0x60)..]);
            if ((kind == 0x4000 || kind == 0x8000) && size >= 0 && offset >= 0 &&
                offset <= mountSize && size <= mountSize - offset)
                valid += 0xA8;
        }
        return valid;
    }

    // Total order-0 information content of the data, in bits.
    private static double Entropy(ReadOnlySpan<byte> data)
    {
        Span<int> counts = stackalloc int[256];
        counts.Clear();
        foreach (byte value in data)
            counts[value]++;

        double bits = 0;
        foreach (int count in counts)
            if (count > 0)
                bits -= count * Math.Log2((double)count / data.Length);
        return bits;
    }

    private static void DecodeBlockInto(byte[] inner, long onDisk, int totalComp, int evenComp,
        int uncompLen, bool kraken, byte[] mount, int mountOff)
    {
        int room = mount.Length - mountOff;
        if (room <= 0)
            return;
        int copyLen = Math.Min(uncompLen, room);

        if (!kraken)
        {
            // Raw store: copy the uncompressed bytes straight through (bounded by the image length).
            if (onDisk >= 0 && onDisk < inner.Length)
            {
                int avail = (int)Math.Min(copyLen, inner.Length - onDisk);
                Array.Copy(inner, onDisk, mount, mountOff, avail);
            }
            return;
        }

        if (onDisk < 0 || onDisk + totalComp > inner.Length || totalComp <= 0)
            return;

        var src = inner.AsSpan((int)onDisk, totalComp);
        int firstChunkComp = uncompLen > Chunk128K ? evenComp : 0;
        var decoded = new byte[uncompLen];

        // The per-chunk newLZ/literal-mode flag bits are not stored in the packed 9-byte CblockInfo, so
        // select them by trying the observed combinations and taking the first that decodes cleanly.
        // Order favours the common case (both sub-chunks newLZ + raw-literal, then sub/delta variants).
        foreach (int flags in FlagCandidates(uncompLen > Chunk128K))
        {
            KrakenDecodeStatus st;
            try { st = KrakenDecoder.DecodeBlock(src, flags, firstChunkComp, decoded); }
            catch { continue; }
            if (st != KrakenDecodeStatus.Success)
                continue;
            Array.Copy(decoded, 0, mount, mountOff, copyLen);
            return;
        }
    }

    private static int[] FlagCandidates(bool multiChunk) => multiChunk
        ? [0x22, 0x02, 0x12, 0x32, 0x23, 0x03, 0x13, 0x33, 0x00, 0x20]
        : [0x02, 0x00, 0x03, 0x01];
}
