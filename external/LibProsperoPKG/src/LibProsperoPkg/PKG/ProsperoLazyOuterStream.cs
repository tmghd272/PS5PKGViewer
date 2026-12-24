using System;
using System.IO;
using LibProsperoPkg.PFS;
using LibProsperoPkg.Util;

namespace LibProsperoPkg.PKG;

/// <summary>
/// Read-only view of an encrypted outer PFS image that decrypts one block at a time, only when read.
/// </summary>
internal sealed class ProsperoLazyOuterStream(
    Stream source, long imageOffset, long imageSize, byte[] tweakKey, byte[] dataKey, int blockSize,
    ProsperoOuterBlockKind[] kinds) : Stream
{
    private readonly XtsBlockTransform xts = new(dataKey, tweakKey);
    private readonly byte[] block = new byte[blockSize];
    private long cached = -1;

    public override long Position { get; set; }
    public override long Length => imageSize;
    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;

    public override int Read(byte[] buffer, int offset, int count)
    {
        int done = 0;
        while (done < count && Position < imageSize)
        {
            long index = Position / blockSize;
            if (index != cached)
            {
                source.Position = imageOffset + index * blockSize;
                source.ReadExactly(block, 0, blockSize);
                ProsperoOuterBlockKind kind = kinds[index];
                if (kind != ProsperoOuterBlockKind.Plaintext)
                    xts.CryptSector(block, ProsperoOuterPfsSignature.BlockSector(
                        (int)index, kind == ProsperoOuterBlockKind.Signed), false);
                cached = index;
            }

            int within = (int)(Position % blockSize);
            int n = Math.Min(count - done, blockSize - within);
            Array.Copy(block, within, buffer, offset + done, n);
            done += n;
            Position += n;
        }

        return done;
    }

    public override long Seek(long offset, SeekOrigin origin)
        => Position = offset + (origin == SeekOrigin.Begin ? 0 : origin == SeekOrigin.Current ? Position : imageSize);

    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing) xts.Dispose();
        base.Dispose(disposing);
    }
}
