using Android.Security.Keystore;
using Algosafe.Core.Keys;
using Java.Security;
using Javax.Crypto;
using Javax.Crypto.Spec;

namespace Algosafe.Mobile;

/// <summary>
/// Protection des clés privées de l'identité par le magasin de clés d'Android (puce sécurisée quand le téléphone en a une) :
/// une clé AES-256 qui ne quitte jamais le magasin chiffre les clés d'Algosafe (AES-GCM). Équivalent du compte Windows sur PC.
/// </summary>
public sealed class KeystoreProtection : ILocalKeyProtection
{
    private const string Store = "AndroidKeyStore";
    private const string Alias = "algosafe-identite";
    private static readonly byte[] Magic = "AKS1"u8.ToArray();

    public string Kind => "magasin-android";

    private static IKey Key()
    {
        var ks = KeyStore.GetInstance(Store)!;
        ks.Load(null);
        if (ks.GetKey(Alias, null) is { } existing) return existing;
        var gen = KeyGenerator.GetInstance(KeyProperties.KeyAlgorithmAes, Store)!;
        gen.Init(new KeyGenParameterSpec.Builder(Alias, KeyStorePurpose.Encrypt | KeyStorePurpose.Decrypt)
            .SetBlockModes(KeyProperties.BlockModeGcm)
            .SetEncryptionPaddings(KeyProperties.EncryptionPaddingNone)
            .SetKeySize(256)
            .Build());
        return gen.GenerateKey()!;
    }

    public byte[] Protect(ReadOnlySpan<byte> secret)
    {
        var cipher = Cipher.GetInstance("AES/GCM/NoPadding")!;
        cipher.Init(CipherMode.EncryptMode, Key());
        var iv = cipher.GetIV()!;
        var sealedBytes = cipher.DoFinal(secret.ToArray())!;
        return [.. Magic, (byte)iv.Length, .. iv, .. sealedBytes];
    }

    public byte[] Unprotect(byte[] blob)
    {
        if (blob.Length < Magic.Length + 1 || !blob.AsSpan(0, Magic.Length).SequenceEqual(Magic))
            throw new UnauthorizedAccessException("Protection inconnue pour ce téléphone.");
        int ivLength = blob[Magic.Length];
        var iv = blob.AsSpan(Magic.Length + 1, ivLength).ToArray();
        var data = blob.AsSpan(Magic.Length + 1 + ivLength).ToArray();
        try
        {
            var cipher = Cipher.GetInstance("AES/GCM/NoPadding")!;
            cipher.Init(CipherMode.DecryptMode, Key(), new GCMParameterSpec(128, iv));
            return cipher.DoFinal(data)!;
        }
        catch (Java.Lang.Exception ex)
        {
            throw new UnauthorizedAccessException("La clé de ce téléphone ne s'ouvre pas : " + ex.Message);
        }
    }
}
