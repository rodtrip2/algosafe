using Algosafe.Core.Files;
using Algosafe.Core.Text;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Core.Sync;

public enum SyncTransfer { None, Sending, Receiving }

/// <summary>
/// Où en est la synchronisation d'un dossier, pour l'affichage (panneau de l'icône) : fichiers à traiter pendant le passage
/// en cours, fichier en cours d'envoi ou de réception, et bilan du dernier passage terminé.
/// </summary>
/// <param name="Total">Fichiers à synchroniser pendant ce passage (0 : rien à faire).</param>
/// <param name="Done">Ceux déjà traités.</param>
/// <param name="Name">Fichier en cours (vide entre deux fichiers).</param>
/// <param name="ItemDone">Octets déjà transférés du fichier en cours.</param>
/// <param name="Files">Fichiers du dossier au dernier passage terminé (null : aucun passage encore).</param>
/// <param name="Waiting">Ceux qui n'ont pas pu être synchronisés (ouverts, retenus, en erreur).</param>
public sealed record SyncActivity(bool Running = false, int Total = 0, int Done = 0, string Name = "", SyncTransfer Transfer = SyncTransfer.None,
    long ItemDone = 0, long ItemSize = 0, int? Files = null, int Waiting = 0)
{
    public static readonly SyncActivity None = new();

    /// <summary>Un passage est en cours et il a quelque chose à faire.</summary>
    public bool Busy => Running && Total > 0;

    /// <summary>Fichiers à jour des deux côtés, d'après le dernier passage.</summary>
    public int Synced => Math.Max(0, (Files ?? 0) - Waiting);

    /// <summary>« Envoi : rapport.docx (62 % de 1,20 Go) », vide si aucun fichier n'est en cours.</summary>
    public string CurrentText
    {
        get
        {
            if (Name.Length == 0) return "";
            var item = Transfer == SyncTransfer.None ? Name : ProgressText.Item(new WorkProgress(0, 0, Name: Name, ItemDone: ItemDone, ItemSize: ItemSize));
            return Transfer switch
            {
                SyncTransfer.Sending => T("Envoi : ", "Sending: ") + item,
                SyncTransfer.Receiving => T("Réception : ", "Receiving: ") + item,
                _ => item,
            };
        }
    }
}

/// <summary>Tient <see cref="SyncActivity"/> à jour pendant un passage. Lu et avancé depuis n'importe quel fil.</summary>
internal sealed class SyncActivityTracker
{
    private readonly object _gate = new();
    private readonly HashSet<Guid> _ids = [];
    private readonly HashSet<string> _names = new(FolderPaths.Comparer);
    private SyncActivity _current = SyncActivity.None;

    public SyncActivity Current { get { lock (_gate) return _current; } }

    /// <summary>Début d'un passage : rien n'est encore compté.</summary>
    public void Begin()
    {
        lock (_gate)
        {
            _ids.Clear();
            _names.Clear();
            _current = new SyncActivity(Running: true, Files: _current.Files, Waiting: _current.Waiting);
        }
    }

    /// <summary>Fichiers à traiter pendant ce passage (fichiers connus ou du partage : identifiant ; nouveaux fichiers du poste : nom).</summary>
    public void Plan(IEnumerable<Guid> ids, IEnumerable<string> names)
    {
        lock (_gate)
        {
            _ids.UnionWith(ids);
            _names.UnionWith(names);
            _current = _current with { Total = _ids.Count + _names.Count };
        }
    }

    /// <summary>Un fichier commence ; à la libération, il est compté comme traité s'il était prévu.</summary>
    public Step Start(Guid? id, string name)
    {
        lock (_gate)
        {
            bool planned = id is { } g ? _ids.Remove(g) : _names.Remove(name);
            if (planned) _current = _current with { Name = name };
            return new Step(this, planned);
        }
    }

    /// <summary>Le contenu du fichier en cours part ou arrive.</summary>
    public void Transfer(SyncTransfer way, string name, long size)
    {
        lock (_gate) if (_current.Running) _current = _current with { Name = name, Transfer = way, ItemDone = 0, ItemSize = size };
    }

    public void Add(long bytes)
    {
        lock (_gate)
            if (_current.Transfer != SyncTransfer.None) _current = _current with { ItemDone = Math.Min(_current.ItemSize, _current.ItemDone + bytes) };
    }

    /// <summary>Passage terminé : bilan. Sans bilan (passage interrompu), l'ancien reste.</summary>
    public void End(int? files, int waiting)
    {
        lock (_gate) _current = files is null ? new SyncActivity(Files: _current.Files, Waiting: _current.Waiting) : new SyncActivity(Files: files, Waiting: waiting);
    }

    private void Finish(bool planned)
    {
        lock (_gate)
            _current = _current with { Done = _current.Done + (planned ? 1 : 0), Name = "", Transfer = SyncTransfer.None, ItemDone = 0, ItemSize = 0 };
    }

    public readonly struct Step(SyncActivityTracker owner, bool planned) : IDisposable
    {
        public void Dispose() => owner.Finish(planned);
    }
}
