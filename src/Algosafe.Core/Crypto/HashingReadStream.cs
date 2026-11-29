using System.Security.Cryptography;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Core.Crypto;

/// <summary>
/// Lecture séquentielle qui calcule l'empreinte SHA-256 de ce qui est lu, au passage : un fichier n'est lu qu'une fois,
/// sans être chargé en mémoire. Longueur et position restent lisibles (pour les métadonnées), le déplacement est refusé.
/// </summary>
public sealed class HashingReadStream(Stream inner, bool leaveOpen = true) : Stream
{
    private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private bool _done;
    public long BytesRead { get; private set; }

    /// <summary>Empreinte de tout ce qui a été lu (à appeler une fois la lecture terminée).</summary>
    public byte[] Hash()
    {
        if (_done) throw new InvalidOperationException(T("Empreinte déjà calculée.", "Hash already computed."));
        _done = true;
        return _hash.GetHashAndReset();
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
    public override int Read(Span<byte> buffer)
    {
        int n = inner.Read(buffer);
        _hash.AppendData(buffer[..n]);
        BytesRead += n;
        return n;
    }

    public override bool CanRead => true;
    public override bool CanSeek => inner.CanSeek;
    public override bool CanWrite => false;
    public override long Length => inner.Length;
    public override long Position { get => inner.Position; set => throw new NotSupportedException(); }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _hash.Dispose(); if (!leaveOpen) inner.Dispose(); }
        base.Dispose(disposing);
    }
}
