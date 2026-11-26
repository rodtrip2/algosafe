using System.Text;

namespace Algosafe.Core.Keys;

/// <summary>
/// SIMULATION NON SÉCURISÉE de DPAPI-NG : le secret est stocké EN CLAIR à côté du SID.
/// Sert uniquement aux tests automatiques et à la démonstration hors domaine Windows.
/// Ne jamais l'utiliser avec de vraies données.
/// </summary>
public sealed class InsecureSimulationProtector(string currentUserSid) : IMemberKeyProtector
{
    private static readonly byte[] Magic = "SIMULATION-NON-SECURISEE:"u8.ToArray();

    public string CurrentUserSid { get; } = currentUserSid;

    public byte[] Protect(string sid, ReadOnlySpan<byte> secret)
    {
        var sidBytes = Encoding.UTF8.GetBytes(sid);
        var blob = new byte[Magic.Length + 1 + sidBytes.Length + secret.Length];
        Magic.CopyTo(blob, 0);
        blob[Magic.Length] = (byte)sidBytes.Length;
        sidBytes.CopyTo(blob, Magic.Length + 1);
        secret.CopyTo(blob.AsSpan(Magic.Length + 1 + sidBytes.Length));
        return blob;
    }

    public byte[]? TryUnprotect(byte[] blob)
    {
        if (blob.Length <= Magic.Length || !blob.AsSpan(0, Magic.Length).SequenceEqual(Magic)) return null;
        int sidLen = blob[Magic.Length];
        var sid = Encoding.UTF8.GetString(blob, Magic.Length + 1, sidLen);
        return sid == CurrentUserSid ? blob[(Magic.Length + 1 + sidLen)..] : null;
    }
}
