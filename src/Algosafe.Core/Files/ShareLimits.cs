using System.Text;
using Algosafe.Core.Recovery;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Core.Files;

/// <summary>
/// Plafonds appliqués à ce qui est lu sur le partage (audit du 30/11, F5) : n'importe quel compte qui écrit sur le partage
/// pourrait y déposer une fiche d'identité, une entrée de journal ou des paramètres Argon2 démesurés, et bloquer ou
/// faire tomber les agents qui les lisent. Les tailles réelles restent très en dessous.
/// </summary>
public static class ShareLimits
{
    /// <summary>Fiche d'identité de l'annuaire (quelques Ko en pratique).</summary>
    public const long IdentityRecord = 256 * 1024;

    /// <summary>Entrée d'une chaîne signée : journal de clés (≈ 1,2 Ko par membre), liste des services, réglages du parc.</summary>
    public const long ChainEntry = 16 * 1024 * 1024;

    /// <summary>Argon2 : 2 Gio de mémoire, 32 passes et 64 fils au plus (par défaut 64 Mio, 3 passes, 1 fil).</summary>
    public const int Argon2MaxMemoryKiB = 2 * 1024 * 1024, Argon2MaxIterations = 32, Argon2MaxParallelism = 64;

    public static byte[] ReadAllBytes(string path, long max)
    {
        using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (s.Length > max)
            throw new InvalidDataException(T($"{Path.GetFileName(path)} est anormalement gros ({s.Length / 1024} Ko) : ignoré.", $"{Path.GetFileName(path)} is abnormally large ({s.Length / 1024} KB): ignored."));
        var bytes = new byte[s.Length];
        s.ReadExactly(bytes);
        return bytes;
    }

    public static string ReadAllText(string path, long max) => Encoding.UTF8.GetString(ReadAllBytes(path, max)).TrimStart('﻿');

    /// <summary>Refuse des paramètres Argon2 lus dans un fichier s'ils sont hors bornes (mémoire ou temps démesurés).</summary>
    public static void Check(Argon2Parameters p)
    {
        if (p.MemoryKiB < 8 || p.MemoryKiB > Argon2MaxMemoryKiB || p.Iterations < 1 || p.Iterations > Argon2MaxIterations
            || p.Parallelism < 1 || p.Parallelism > Argon2MaxParallelism)
            throw new InvalidDataException(T("Paramètres de dérivation du code hors bornes : fichier refusé.", "Code derivation parameters out of bounds: file refused."));
    }
}
