using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Algosafe.Core.Recovery;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Core.Keys;

/// <summary>
/// Clé de sécurité FIDO2 (YubiKey…) par l'API WebAuthn de Windows (webauthn.dll, Windows 10 1903 et plus) : création d'un
/// identifiant de clé non résident avec hmac-secret, puis calcul du secret PRF. Windows affiche lui-même ses fenêtres
/// (code PIN de la clé, « touchez votre clé »). Les sels passent par la transformation PRF de WebAuthn
/// (SHA-256("WebAuthn PRF" ‖ 0 ‖ sel)), ce qui n'exige aucun droit d'administrateur.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsSecurityKey(IntPtr window = default) : IPrfSecurityKey
{
    private const uint TimeoutMs = 120_000;
    private const uint AttachmentCrossPlatform = 2;     // clé externe (USB/NFC), pas Windows Hello
    private const uint UserVerificationRequired = 1;    // code PIN de la clé exigé
    private const uint AttestationNone = 1;
    private const uint CredProtectUvRequired = 3;       // l'identifiant ne sert à rien sans le PIN
    private const int CoseEs256 = -7;

    /// <summary>Version de l'API WebAuthn de Windows (0 si absente).</summary>
    public static uint ApiVersion()
    {
        try { return WebAuthNGetApiVersionNumber(); }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return 0; }
    }

    /// <summary>Vrai si Windows sait demander le secret PRF à une clé de sécurité (API WebAuthn 4 ou plus, Windows 11 en pratique).</summary>
    public static bool IsAvailable() => ApiVersion() >= 4;

    private IntPtr Window => window != IntPtr.Zero ? window : GetForegroundWindow();

    public byte[] Register(string rpId, string label)
    {
        RequireApi();
        using var mem = new Allocations();
        var rp = new RpEntity { dwVersion = 1, pwszId = mem.Str(rpId), pwszName = mem.Str("Algosafe") };
        var userId = RandomNumberGenerator.GetBytes(16);
        var userName = T($"Récupération Algosafe — {label}", $"Algosafe recovery — {label}");
        var user = new UserEntity { dwVersion = 1, cbId = (uint)userId.Length, pbId = mem.Bytes(userId), pwszName = mem.Str(userName), pwszDisplayName = mem.Str(userName) };
        var param = new CoseParameter { dwVersion = 1, pwszCredentialType = mem.Str("public-key"), lAlg = CoseEs256 };
        var pars = new CoseParameters { cCredentialParameters = 1, pCredentialParameters = mem.Struct(param) };
        var clientData = ClientData(mem, "webauthn.create");

        var hmacSecret = mem.Struct(1); // BOOL TRUE
        // credProtect demandé mais pas exigé : une clé qui ne le gère pas était refusée par Windows (« Cette clé de sécurité
        // ne peut pas être utilisée », essai du 8/12). Le PIN reste exigé à chaque ouverture (UserVerificationRequired).
        var credProtect = mem.Struct(new CredProtectIn { dwCredProtect = CredProtectUvRequired, bRequireCredProtect = 0 });
        var extensions = new[]
        {
            new Extension { pwszExtensionIdentifier = mem.Str("hmac-secret"), cbExtension = 4, pvExtension = hmacSecret },
            new Extension { pwszExtensionIdentifier = mem.Str("credProtect"), cbExtension = (uint)Marshal.SizeOf<CredProtectIn>(), pvExtension = credProtect },
        };
        var options = new MakeCredentialOptions
        {
            dwVersion = 4, dwTimeoutMilliseconds = TimeoutMs,
            Extensions = new Extensions { cExtensions = (uint)extensions.Length, pExtensions = mem.Array(extensions) },
            dwAuthenticatorAttachment = AttachmentCrossPlatform, dwUserVerificationRequirement = UserVerificationRequired,
            dwAttestationConveyancePreference = AttestationNone,
        };
        int hr = WebAuthNAuthenticatorMakeCredential(Window, mem.Struct(rp), mem.Struct(user), mem.Struct(pars), mem.Struct(clientData), mem.Struct(options), out var result);
        try
        {
            Check(hr, result, registering: true);
            var att = Marshal.PtrToStructure<CredentialAttestation>(result);
            if (att.cbCredentialId == 0 || att.pbCredentialId == IntPtr.Zero) throw new CryptographicException(T("La clé de sécurité n'a pas renvoyé d'identifiant.", "The security key returned no credential."));
            var id = new byte[att.cbCredentialId];
            Marshal.Copy(att.pbCredentialId, id, 0, id.Length);
            return id;
        }
        finally { if (result != IntPtr.Zero) WebAuthNFreeCredentialAttestation(result); }
    }

    public (byte[] CredentialId, byte[] Output) Evaluate(string rpId, IReadOnlyList<byte[]> credentialIds, byte[] salt)
    {
        RequireApi();
        if (credentialIds.Count == 0) throw new ArgumentException(T("Aucune clé de sécurité enregistrée.", "No registered security key."));
        using var mem = new Allocations();
        var creds = credentialIds.Select(id => new Credential { dwVersion = 1, cbId = (uint)id.Length, pbId = mem.Bytes(id), pwszCredentialType = mem.Str("public-key") }).ToArray();
        var saltStruct = new HmacSecretSalt { cbFirst = (uint)salt.Length, pbFirst = mem.Bytes(salt) };
        var saltValues = new HmacSecretSaltValues { pGlobalHmacSalt = mem.Struct(saltStruct) };
        var options = new GetAssertionOptions
        {
            dwVersion = 6, dwTimeoutMilliseconds = TimeoutMs,
            CredentialList = new Credentials { cCredentials = (uint)creds.Length, pCredentials = mem.Array(creds) },
            dwAuthenticatorAttachment = AttachmentCrossPlatform, dwUserVerificationRequirement = UserVerificationRequired,
            pHmacSecretSaltValues = mem.Struct(saltValues),
        };
        var clientData = ClientData(mem, "webauthn.get");
        int hr = WebAuthNAuthenticatorGetAssertion(Window, mem.Str(rpId), mem.Struct(clientData), mem.Struct(options), out var result);
        try
        {
            Check(hr, result, registering: false);
            var assertion = Marshal.PtrToStructure<Assertion>(result);
            if (assertion.dwVersion < 3 || assertion.pHmacSecret == IntPtr.Zero)
                throw new CryptographicException(T("La clé de sécurité n'a pas renvoyé de secret PRF (hmac-secret) : elle ne le prend pas en charge, ou Windows est trop ancien.",
                                                   "The security key returned no PRF (hmac-secret) secret: it does not support it, or Windows is too old."));
            var secret = Marshal.PtrToStructure<HmacSecretSalt>(assertion.pHmacSecret);
            if (secret.cbFirst != 32 || secret.pbFirst == IntPtr.Zero) throw new CryptographicException(T("Secret PRF de longueur inattendue.", "PRF secret of unexpected length."));
            var output = new byte[32];
            Marshal.Copy(secret.pbFirst, output, 0, 32);
            var id = new byte[assertion.Credential.cbId];
            Marshal.Copy(assertion.Credential.pbId, id, 0, id.Length);
            return (id, output);
        }
        finally { if (result != IntPtr.Zero) WebAuthNFreeAssertion(result); }
    }

    private static void RequireApi()
    {
        var v = ApiVersion();
        if (v < 4) throw new PlatformNotSupportedException(T($"Windows ne permet pas d'utiliser une clé de sécurité pour la récupération (API WebAuthn {v}, 4 nécessaire : Windows 11 ou Windows 10 à jour).",
                                                             $"Windows cannot use a security key for recovery (WebAuthn API {v}, 4 needed: Windows 11 or an up-to-date Windows 10)."));
    }

    private static ClientDataStruct ClientData(Allocations mem, string type)
    {
        // Personne ne vérifie ces données (aucun serveur) ; WebAuthn exige seulement qu'elles existent et soient hachées.
        var challenge = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var json = Encoding.UTF8.GetBytes($"{{\"type\":\"{type}\",\"challenge\":\"{challenge}\",\"origin\":\"https://{RecoveryKeys.SecurityKeyRpId}\",\"crossOrigin\":false}}");
        return new ClientDataStruct { dwVersion = 1, cbClientDataJSON = (uint)json.Length, pbClientDataJSON = mem.Bytes(json), pwszHashAlgId = mem.Str("SHA-256") };
    }

    private static void Check(int hr, IntPtr result, bool registering)
    {
        if (hr == 0 && result != IntPtr.Zero) return;
        string name;
        try { name = Marshal.PtrToStringUni(WebAuthNGetErrorName(hr)) ?? ""; }
        catch (EntryPointNotFoundException) { name = ""; }
        bool cancelled = hr is unchecked((int)0x800704C7) or unchecked((int)0x80090036); // ERROR_CANCELLED, NTE_USER_CANCELLED
        var message = name switch
        {
            _ when cancelled && registering => T("Opération annulée. Si Windows affichait « Cette clé de sécurité ne peut pas être utilisée », elle ne gère pas ce qui est demandé (FIDO2 avec code PIN et hmac-secret) : indiquez son modèle.",
                                                 "Operation cancelled. If Windows showed \"This security key can't be used\", it does not support what is required (FIDO2 with PIN and hmac-secret): give its model."),
            _ when cancelled => T("Opération annulée, ou clé de sécurité non enregistrée pour cette clé de récupération.", "Operation cancelled, or security key not registered for this recovery key."),
            "NotAllowedError" => T("Opération annulée, délai dépassé, ou clé de sécurité non reconnue pour cette clé de récupération.", "Operation cancelled, timed out, or security key not recognised for this recovery key."),
            "NotSupportedError" or "ConstraintError" => T("Cette clé de sécurité ne prend pas en charge ce qui est demandé (code PIN FIDO2 et hmac-secret nécessaires).", "This security key does not support what is required (FIDO2 PIN and hmac-secret needed)."),
            _ => T("La clé de sécurité a refusé l'opération.", "The security key refused the operation."),
        };
        throw new CryptographicException($"{message} (0x{hr:X8}{(name.Length > 0 ? " " + name : "")})");
    }

    /// <summary>Mémoire non gérée d'un appel, libérée d'un bloc (les chaînes et tableaux sont effacés).</summary>
    private sealed class Allocations : IDisposable
    {
        private readonly List<(IntPtr Ptr, int Size)> _blocks = [];

        private IntPtr Alloc(int size)
        {
            var p = Marshal.AllocHGlobal(Math.Max(size, 1));
            _blocks.Add((p, size));
            return p;
        }

        public IntPtr Str(string s)
        {
            var bytes = Encoding.Unicode.GetBytes(s + "\0");
            return Bytes(bytes);
        }

        public IntPtr Bytes(byte[] data)
        {
            var p = Alloc(data.Length);
            Marshal.Copy(data, 0, p, data.Length);
            return p;
        }

        public IntPtr Struct<TStruct>(TStruct value) where TStruct : struct
        {
            var p = Alloc(Marshal.SizeOf<TStruct>());
            Marshal.StructureToPtr(value, p, false);
            return p;
        }

        public IntPtr Array<TStruct>(TStruct[] values) where TStruct : struct
        {
            int size = Marshal.SizeOf<TStruct>();
            var p = Alloc(size * values.Length);
            for (int i = 0; i < values.Length; i++) Marshal.StructureToPtr(values[i], p + i * size, false);
            return p;
        }

        public void Dispose()
        {
            foreach (var (p, size) in _blocks)
            {
                for (int i = 0; i < size; i++) Marshal.WriteByte(p, i, 0);
                Marshal.FreeHGlobal(p);
            }
            _blocks.Clear();
        }
    }

    // Structures de webauthn.h (alignement naturel, comme le compilateur C).
#pragma warning disable CS0649, IDE1006
    [StructLayout(LayoutKind.Sequential)] private struct RpEntity { public uint dwVersion; public IntPtr pwszId, pwszName, pwszIcon; }
    [StructLayout(LayoutKind.Sequential)] private struct UserEntity { public uint dwVersion, cbId; public IntPtr pbId, pwszName, pwszIcon, pwszDisplayName; }
    [StructLayout(LayoutKind.Sequential)] private struct CoseParameter { public uint dwVersion; public IntPtr pwszCredentialType; public int lAlg; }
    [StructLayout(LayoutKind.Sequential)] private struct CoseParameters { public uint cCredentialParameters; public IntPtr pCredentialParameters; }
    [StructLayout(LayoutKind.Sequential)] private struct ClientDataStruct { public uint dwVersion, cbClientDataJSON; public IntPtr pbClientDataJSON, pwszHashAlgId; }
    [StructLayout(LayoutKind.Sequential)] private struct Credential { public uint dwVersion, cbId; public IntPtr pbId, pwszCredentialType; }
    [StructLayout(LayoutKind.Sequential)] private struct Credentials { public uint cCredentials; public IntPtr pCredentials; }
    [StructLayout(LayoutKind.Sequential)] private struct Extension { public IntPtr pwszExtensionIdentifier; public uint cbExtension; public IntPtr pvExtension; }
    [StructLayout(LayoutKind.Sequential)] private struct Extensions { public uint cExtensions; public IntPtr pExtensions; }
    [StructLayout(LayoutKind.Sequential)] private struct CredProtectIn { public uint dwCredProtect; public int bRequireCredProtect; }
    [StructLayout(LayoutKind.Sequential)] private struct HmacSecretSalt { public uint cbFirst; public IntPtr pbFirst; public uint cbSecond; public IntPtr pbSecond; }
    [StructLayout(LayoutKind.Sequential)] private struct HmacSecretSaltValues { public IntPtr pGlobalHmacSalt; public uint cCredWithHmacSecretSaltList; public IntPtr pCredWithHmacSecretSaltList; }

    /// <summary>WEBAUTHN_AUTHENTICATOR_MAKE_CREDENTIAL_OPTIONS, champs des versions 1 à 4.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct MakeCredentialOptions
    {
        public uint dwVersion, dwTimeoutMilliseconds;
        public Credentials CredentialList;
        public Extensions Extensions;
        public uint dwAuthenticatorAttachment;
        public int bRequireResidentKey;
        public uint dwUserVerificationRequirement, dwAttestationConveyancePreference, dwFlags;
        public IntPtr pCancellationId, pExcludeCredentialList;
        public uint dwEnterpriseAttestation, dwLargeBlobSupport;
        public int bPreferResidentKey;
    }

    /// <summary>WEBAUTHN_AUTHENTICATOR_GET_ASSERTION_OPTIONS, champs des versions 1 à 6.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct GetAssertionOptions
    {
        public uint dwVersion, dwTimeoutMilliseconds;
        public Credentials CredentialList;
        public Extensions Extensions;
        public uint dwAuthenticatorAttachment, dwUserVerificationRequirement, dwFlags;
        public IntPtr pwszU2fAppId, pbU2fAppId, pCancellationId, pAllowCredentialList;
        public uint dwCredLargeBlobOperation, cbCredLargeBlob;
        public IntPtr pbCredLargeBlob, pHmacSecretSaltValues;
        public int bBrowserInPrivateMode;
    }

    /// <summary>Début de WEBAUTHN_CREDENTIAL_ATTESTATION (version 1), jusqu'à l'identifiant de clé.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct CredentialAttestation
    {
        public uint dwVersion;
        public IntPtr pwszFormatType;
        public uint cbAuthenticatorData;
        public IntPtr pbAuthenticatorData;
        public uint cbAttestation;
        public IntPtr pbAttestation;
        public uint dwAttestationDecodeType;
        public IntPtr pvAttestationDecode;
        public uint cbAttestationObject;
        public IntPtr pbAttestationObject;
        public uint cbCredentialId;
        public IntPtr pbCredentialId;
    }

    /// <summary>Début de WEBAUTHN_ASSERTION, jusqu'au secret PRF (version 3).</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct Assertion
    {
        public uint dwVersion, cbAuthenticatorData;
        public IntPtr pbAuthenticatorData;
        public uint cbSignature;
        public IntPtr pbSignature;
        public Credential Credential;
        public uint cbUserId;
        public IntPtr pbUserId;
        public Extensions Extensions;
        public uint cbCredLargeBlob;
        public IntPtr pbCredLargeBlob;
        public uint dwCredLargeBlobStatus;
        public IntPtr pHmacSecret;
    }
#pragma warning restore CS0649, IDE1006

    [DllImport("webauthn.dll")] private static extern uint WebAuthNGetApiVersionNumber();
    [DllImport("webauthn.dll")] private static extern int WebAuthNAuthenticatorMakeCredential(IntPtr hWnd, IntPtr rp, IntPtr user, IntPtr pubKeyCredParams, IntPtr clientData, IntPtr options, out IntPtr attestation);
    [DllImport("webauthn.dll")] private static extern int WebAuthNAuthenticatorGetAssertion(IntPtr hWnd, IntPtr rpId, IntPtr clientData, IntPtr options, out IntPtr assertion);
    [DllImport("webauthn.dll")] private static extern void WebAuthNFreeCredentialAttestation(IntPtr attestation);
    [DllImport("webauthn.dll")] private static extern void WebAuthNFreeAssertion(IntPtr assertion);
    [DllImport("webauthn.dll")] private static extern IntPtr WebAuthNGetErrorName(int hr);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
}
