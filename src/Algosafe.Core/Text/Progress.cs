using System.Diagnostics;
using System.Globalization;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Core.Text;

/// <summary>
/// Avancement d'un traitement long (chiffrement d'un dossier, retrait du chiffrement, sauvegarde, restauration, copie).
/// <see cref="Done"/> et <see cref="Total"/> sont des unités de travail (des octets, éventuellement pondérés : un fichier
/// chiffré est lu deux fois et relu une fois) : la barre avance pendant un gros fichier, pas seulement entre deux fichiers.
/// </summary>
/// <param name="Item">Rang (à partir de 0) de l'élément en cours.</param>
/// <param name="Items">Nombre d'éléments (0 : un seul traitement sans liste, par exemple une copie).</param>
/// <param name="Name">Élément en cours (chemin dans le dossier, nom de fichier).</param>
/// <param name="ItemDone">Octets déjà traités de l'élément en cours.</param>
/// <param name="ItemSize">Taille de l'élément en cours.</param>
public readonly record struct WorkProgress(long Done, long Total, int Item = 0, int Items = 0, string Name = "", long ItemDone = 0, long ItemSize = 0)
{
    /// <summary>Fraction faite, entre 0 et 1 (0 si le total est inconnu).</summary>
    public double Fraction => Total <= 0 ? 0 : Math.Clamp((double)Done / Total, 0, 1);
}

/// <summary>
/// Compte l'avancement d'une liste d'éléments pondérés et le transmet à un <see cref="IProgress{T}"/> :
/// au plus toutes les 100 ms pendant un élément (les flux appellent <see cref="Add"/> à chaque bloc), toujours au
/// début de chaque élément et à la fin. Sans destinataire, ne fait rien.
/// </summary>
public sealed class ProgressCounter(IProgress<WorkProgress>? sink, long total, int items)
{
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private long _base, _current, _weight, _size, _lastReport = long.MinValue;
    private int _item;
    private string _name = "";

    public long Total { get; private set; } = total;

    /// <summary>Début d'un élément de <paramref name="size"/> octets, qui compte pour <paramref name="weight"/> unités.</summary>
    public void Begin(int item, string name, long size, long weight)
    {
        _item = item; _name = name; _size = size; _weight = Math.Max(0, weight); _current = 0;
        Report(force: true);
    }

    /// <summary><paramref name="units"/> unités de plus pour l'élément en cours (sans dépasser son poids).</summary>
    public void Add(long units)
    {
        if (sink is null || units <= 0) return;
        _current = Math.Min(_weight, _current + units);
        Report(force: false);
    }

    /// <summary>Élément terminé (ou abandonné) : tout son poids est compté.</summary>
    public void End()
    {
        _base += _weight;
        _current = _weight = 0;
    }

    /// <summary>Le total change en cours de route (fichiers arrivés pendant le traitement).</summary>
    public void Grow(long more) => Total += more;

    /// <summary>Fin du traitement : barre pleine.</summary>
    public void Finish(int items)
    {
        _base = Total; _current = 0; _weight = 0;
        sink?.Report(new WorkProgress(Total, Total, items, items));
    }

    private void Report(bool force)
    {
        if (sink is null) return;
        var now = _clock.ElapsedMilliseconds;
        if (!force && now - _lastReport < 100) return;
        _lastReport = now;
        long itemDone = _weight <= 0 ? 0 : (long)((double)_current / _weight * _size);
        sink.Report(new WorkProgress(Math.Min(Total, _base + _current), Total, _item, items, _name, itemDone, _size));
    }
}

/// <summary>
/// Estimation du temps restant : vitesse mesurée sur les 30 dernières secondes (la vitesse d'un partage réseau varie),
/// lissée pour que l'affichage ne saute pas d'une valeur à l'autre. Rien avant 3 secondes ni avant le premier octet.
/// </summary>
public sealed class RemainingTime
{
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(30), Warmup = TimeSpan.FromSeconds(3);
    private readonly Queue<(TimeSpan At, long Done)> _samples = new();
    private TimeSpan? _shown;
    private TimeSpan _shownAt;

    /// <summary>Temps restant estimé, ou null tant qu'on ne peut rien dire de sérieux.</summary>
    public TimeSpan? Update(long done, long total, TimeSpan elapsed)
    {
        if (total <= 0) return null;
        if (done >= total) return _shown = TimeSpan.Zero;
        if (_samples.Count == 0 || elapsed - _samples.Last().At >= TimeSpan.FromMilliseconds(200)) _samples.Enqueue((elapsed, done));
        while (_samples.Count > 2 && elapsed - _samples.Peek().At > Window) _samples.Dequeue();
        if (elapsed < Warmup || done <= 0) return null;

        double overall = done / elapsed.TotalSeconds;
        var (oldAt, oldDone) = _samples.Peek();
        double span = (elapsed - oldAt).TotalSeconds;
        double recent = span >= 5 ? (done - oldDone) / span : overall;
        // Vitesse récente nulle (gros fichier bloqué un moment) : on garde la moyenne, plutôt qu'un temps infini.
        double rate = recent > 0 ? recent : overall;
        if (rate <= 0) return _shown;
        var raw = TimeSpan.FromSeconds(Math.Min((total - done) / rate, TimeSpan.FromDays(30).TotalSeconds));
        if (_shown is { } previous)
        {
            // Lissage : l'ancienne estimation, décomptée du temps écoulé, pèse 70 %.
            var predicted = previous - (elapsed - _shownAt);
            if (predicted < TimeSpan.Zero) predicted = TimeSpan.Zero;
            raw = TimeSpan.FromSeconds(predicted.TotalSeconds * 0.7 + raw.TotalSeconds * 0.3);
        }
        _shown = raw;
        _shownAt = elapsed;
        return raw;
    }
}

/// <summary>Textes d'avancement communs aux fenêtres et à l'outil en ligne de commande.</summary>
public static class ProgressText
{
    /// <summary>« environ 3 min restantes », « moins d'une minute »… ou l'attente d'une estimation.</summary>
    public static string Remaining(TimeSpan? left)
    {
        if (left is not { } t) return T("estimation du temps restant…", "estimating time left…");
        if (t.TotalSeconds < 10) return T("presque terminé", "almost done");
        if (t.TotalSeconds < 60) return T("moins d'une minute restante", "less than a minute left");
        if (t.TotalMinutes < 60)
        {
            int m = (int)Math.Ceiling(t.TotalMinutes);
            return T($"environ {m} min restante{(m > 1 ? "s" : "")}", $"about {m} min left");
        }
        int h = (int)t.TotalHours, min = (int)Math.Round(t.TotalMinutes - h * 60.0);
        if (min == 60) { h++; min = 0; }
        return T($"environ {h} h {min:00} restantes", $"about {h} h {min:00} left");
    }

    /// <summary>Taille lisible : « 850 Ko », « 12,3 Mo », « 1,25 Go ».</summary>
    public static string Size(long bytes)
    {
        var culture = English ? CultureInfo.InvariantCulture : CultureInfo.GetCultureInfo("fr-FR");
        string[] units = English ? ["B", "KB", "MB", "GB", "TB"] : ["o", "Ko", "Mo", "Go", "To"];
        double v = bytes;
        int u = 0;
        while (v >= 1024 && u < units.Length - 1) { v /= 1024; u++; }
        var format = u == 0 || v >= 100 ? "0" : v >= 10 ? "0.0" : "0.00";
        return v.ToString(format, culture) + " " + units[u];
    }

    /// <summary>Durée écoulée courte : « 45 s », « 3 min 05 s ».</summary>
    public static string Elapsed(TimeSpan t) =>
        t.TotalSeconds < 60 ? $"{(int)t.TotalSeconds} s" : t.TotalHours < 1 ? $"{(int)t.TotalMinutes} min {t.Seconds:00} s" : $"{(int)t.TotalHours} h {t.Minutes:00} min";

    /// <summary>
    /// Ligne de résumé : « 45 % · fichier 12 sur 340 · environ 3 min restantes », ou pour une copie sans liste
    /// « 45 % · 31,5 Mo sur 70,0 Mo · … ».
    /// </summary>
    public static string Summary(WorkProgress p, TimeSpan? left)
    {
        var parts = new List<string> { $"{(int)(p.Fraction * 100)} %" };
        if (p.Items > 0) parts.Add(T($"fichier {Math.Min(p.Item + 1, p.Items)} sur {p.Items}", $"file {Math.Min(p.Item + 1, p.Items)} of {p.Items}"));
        else if (p.Total > 0) parts.Add(T($"{Size(p.Done)} sur {Size(p.Total)}", $"{Size(p.Done)} of {Size(p.Total)}"));
        parts.Add(Remaining(left));
        return string.Join(" · ", parts);
    }

    /// <summary>Élément en cours, avec son propre pourcentage s'il est gros (au-delà de 4 Mo) : « film.mp4 (62 % de 1,2 Go) ».</summary>
    public static string Item(WorkProgress p)
    {
        if (p.Name.Length == 0) return "";
        if (p.ItemSize < 4L << 20) return p.Name;
        int pct = (int)Math.Clamp(p.ItemDone * 100 / p.ItemSize, 0, 100);
        return T($"{p.Name} ({pct} % de {Size(p.ItemSize)})", $"{p.Name} ({pct} % of {Size(p.ItemSize)})");
    }
}

/// <summary>Lecture qui signale chaque bloc lu ; longueur et position restent celles du flux d'origine (pour les métadonnées).</summary>
public sealed class ProgressReadStream(Stream inner, Action<long> read, bool leaveOpen = true) : Stream
{
    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
    public override int Read(Span<byte> buffer)
    {
        int n = inner.Read(buffer);
        if (n > 0) read(n);
        return n;
    }

    public override bool CanRead => true;
    public override bool CanSeek => inner.CanSeek;
    public override bool CanWrite => false;
    public override long Length => inner.Length;
    public override long Position { get => inner.Position; set => inner.Position = value; }
    public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    protected override void Dispose(bool disposing) { if (disposing && !leaveOpen) inner.Dispose(); base.Dispose(disposing); }
}

/// <summary>Écriture qui signale chaque bloc écrit.</summary>
public sealed class ProgressWriteStream(Stream inner, Action<long> written, bool leaveOpen = true) : Stream
{
    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
    public override void Write(ReadOnlySpan<byte> buffer)
    {
        inner.Write(buffer);
        if (buffer.Length > 0) written(buffer.Length);
    }

    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => inner.Length;
    public override long Position { get => inner.Position; set => throw new NotSupportedException(); }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void Flush() => inner.Flush();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    protected override void Dispose(bool disposing) { if (disposing && !leaveOpen) inner.Dispose(); base.Dispose(disposing); }
}

/// <summary>Copie de fichiers par blocs de 1 Mio, avec avancement (programme d'installation, clé USB).</summary>
public static class ProgressCopy
{
    /// <summary>
    /// Copie <paramref name="from"/> vers <paramref name="to"/> (remplacé), en passant par un fichier temporaire à côté :
    /// une copie interrompue ne laisse pas un programme tronqué. <paramref name="copied"/> reçoit chaque bloc écrit.
    /// </summary>
    public static void CopyFile(string from, string to, Action<long>? copied, CancellationToken cancel = default)
    {
        var tmp = to + ".copie";
        try
        {
            using (var input = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan))
            using (var output = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
            {
                var buffer = new byte[1 << 20];
                int n;
                while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    cancel.ThrowIfCancellationRequested();
                    output.Write(buffer, 0, n);
                    copied?.Invoke(n);
                }
                output.Flush(flushToDisk: true); // clé USB : les données sont vraiment écrites quand la barre arrive au bout
            }
            Files.BusyFile.Retry(() => File.Move(tmp, to, overwrite: true)); // antivirus qui relit la copie
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }
}
