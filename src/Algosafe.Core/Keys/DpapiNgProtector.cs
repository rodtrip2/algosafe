using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Core.Keys;

/// <summary>
/// DPAPI-NG (CNG Data Protection) avec un descripteur « SID=... » d'un seul compte.
/// Validé sur le domaine le 26/11 : fonctionne hors ligne (même session et après redémarrage),
/// mais un descripteur OR est limité à 8 SID, d'où une enveloppe par membre.
/// Hors domaine, c'est l'identité sans domaine (<see cref="PcIdentity"/>) qui sert.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class DpapiNgProtector : IMemberKeyProtector
{
    private const uint NCRYPT_SILENT_FLAG = 0x40;

    /// <summary>Protecteur DPAPI-NG du domaine pour le compte courant.</summary>
    public static DpapiNgProtector Create() => new();

    public string CurrentUserSid { get; } = WindowsIdentity.GetCurrent().User?.Value
        ?? throw new InvalidOperationException(T("SID du compte courant introuvable.", "Current account SID not found."));

    /// <summary>Dernier code d'erreur Windows (0x8009002C = enveloppe destinée à un autre compte).</summary>
    public int LastStatus { get; private set; }

    public byte[] Protect(string sid, ReadOnlySpan<byte> secret)
    {
        if (!sid.StartsWith("S-1-", StringComparison.Ordinal) || sid.Any(char.IsWhiteSpace))
            throw new ArgumentException(T("SID invalide.", "Invalid SID."), nameof(sid));
        return ProtectWith("SID=" + sid, secret);
    }

    /// <summary>Chiffre pour un descripteur DPAPI-NG (« SID=… », « LOCAL=user »).</summary>
    internal static byte[] ProtectWith(string descriptor, ReadOnlySpan<byte> secret)
    {
        int status = NCryptCreateProtectionDescriptor(descriptor, 0, out var hDesc);
        if (status != 0) throw new ExternalException($"NCryptCreateProtectionDescriptor : 0x{status:X8}", status);
        try
        {
            var data = secret.ToArray();
            status = NCryptProtectSecret(hDesc, NCRYPT_SILENT_FLAG, data, (uint)data.Length,
                IntPtr.Zero, IntPtr.Zero, out var pBlob, out var blobLen);
            Array.Clear(data);
            if (status != 0) throw new ExternalException($"NCryptProtectSecret : 0x{status:X8}", status);
            try
            {
                var blob = new byte[blobLen];
                Marshal.Copy(pBlob, blob, 0, (int)blobLen);
                return blob;
            }
            finally { LocalFree(pBlob); }
        }
        finally { NCryptCloseProtectionDescriptor(hDesc); }
    }

    public byte[]? TryUnprotect(byte[] blob)
    {
        var data = UnprotectBlob(blob, out var status);
        LastStatus = status;
        return data;
    }

    /// <summary>Déchiffre une enveloppe DPAPI-NG ; null (et le code d'erreur) si elle n'est pas destinée à ce compte.</summary>
    internal static byte[]? UnprotectBlob(byte[] blob, out int status)
    {
        status = NCryptUnprotectSecret(IntPtr.Zero, NCRYPT_SILENT_FLAG, blob, (uint)blob.Length,
            IntPtr.Zero, IntPtr.Zero, out var pData, out var dataLen);
        if (status != 0) return null;
        try
        {
            var data = new byte[dataLen];
            Marshal.Copy(pData, data, 0, (int)dataLen);
            return data;
        }
        finally
        {
            // Efface le secret dans la mémoire allouée par Windows avant de la libérer.
            for (int i = 0; i < dataLen; i++) Marshal.WriteByte(pData, i, 0);
            LocalFree(pData);
        }
    }

    [DllImport("ncrypt.dll", CharSet = CharSet.Unicode)]
    private static extern int NCryptCreateProtectionDescriptor(string descriptor, uint flags, out IntPtr hDescriptor);
    [DllImport("ncrypt.dll")]
    private static extern int NCryptCloseProtectionDescriptor(IntPtr hDescriptor);
    [DllImport("ncrypt.dll")]
    private static extern int NCryptProtectSecret(IntPtr hDescriptor, uint flags, byte[] data, uint dataLen,
        IntPtr memPara, IntPtr hWnd, out IntPtr blob, out uint blobLen);
    [DllImport("ncrypt.dll")]
    private static extern int NCryptUnprotectSecret(IntPtr phDescriptor, uint flags, byte[] blob, uint blobLen,
        IntPtr memPara, IntPtr hWnd, out IntPtr data, out uint dataLen);
    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr h);
}
