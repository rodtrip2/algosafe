using Algosafe.Core.Diagnostics;
using System.Security.AccessControl;
using System.Text.Json;
using Algosafe.Agent.CloudFiles;
using Algosafe.Core.Keys;
using Algosafe.Core.Recovery;
using Algosafe.Core.Services;
using Algosafe.Core.Sync;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

/// <summary>
/// Fait vivre un dossier : racine Cloud Files, moteur de synchronisation, passages périodiques
/// (toutes les minutes) et déclenchés par les changements locaux ou sur le partage.
/// Si le partage est injoignable, les fichiers disponibles hors ligne restent utilisables ; l'agent réessaie
/// chaque minute et efface les copies en clair après 7 jours sans partage.
/// </summary>
internal sealed partial class FolderAgent : IDisposable
{
    private readonly FolderLink _link;
    private readonly AgentConfig _config;
    private readonly IMemberKeyProtector _protector;
    private readonly IdentityStore _identities;
    private readonly CloudFilesView _view;
    private readonly SyncState _state;
    private readonly SyncRoot _root;
    private readonly string _statePath;
    /// <summary>Versions de fichiers déjà vues valides par ce poste (pour rechiffrer après un retrait).</summary>
    private readonly KnownVersions? _known;
    private readonly Action<string> _log;
    private readonly System.Threading.Timer _timer;
    private readonly System.Threading.Timer _debounce;
    private readonly FileSystemWatcher _localWatcher;
    private readonly object _syncLock = new();
    /// <summary>Agent arrêté : plus aucun passage, même déjà programmé par une minuterie.</summary>
    private volatile bool _disposed;
    private readonly string _servicesPath;
    /// <summary>Faux si la liste a été trouvée par recherche (dossier parent, autre dossier relié) : elle n'est alors suivie que déjà épinglée.</summary>
    private readonly bool _servicesChosen;
    private ServiceDirectory? _services;
    private string? _servicesWarning;
    private SecureFolder? _folder;

    /// <summary>
    /// Dossier ouvert, lu sans attendre la fin d'un passage en cours : un passage tient <see cref="_syncLock"/> pendant
    /// tout son travail (tout le contenu téléchargé quand le dossier devient disponible hors ligne), et l'interface qui
    /// attendait ce verrou restait figée.
    /// </summary>
    private SecureFolder? CurrentFolder => Volatile.Read(ref _folder);
    private SyncEngine? _engine;
    private FileSystemWatcher? _shareWatcher;
    /// <summary>Mode parano sans partage : moteur de lecture seule sur la copie chiffrée, pour ouvrir les fichiers.</summary>
    private SecureFolder? _mirrorFolder;
    private SyncEngine? _mirrorEngine;
    private readonly object _mirrorLock = new();

    public string LocalPath { get; }

    /// <summary>
    /// Dossier à ouvrir dans l'Explorateur : le dossier créé sur le partage lui-même quand il est transparent (il montre
    /// alors les fichiers en clair), sinon la copie locale. Partage injoignable : la copie locale, sans attendre le réseau.
    /// </summary>
    public string ExplorerPath => ShareRedirect.Enabled && (IsOpen || LastSync is null) && ShareRedirect.IsApplied(_link.SharePath) ? _link.SharePath : LocalPath;

    public string Name => _link.LocalName;

    /// <summary>Nom du dossier : signé dans le journal par un administrateur, sinon le dernier connu sur ce poste.</summary>
    public string FolderName => _folder?.Journal.Current.Name ?? _link.LastName ?? ShareLeaf;
    private string ShareLeaf => Path.GetFileName(_link.SharePath.TrimEnd('\\', '/'));

    public DateTimeOffset? LastSync { get; private set; }
    /// <summary>État « à jour » (comparé par le diagnostic).</summary>
    public static string UpToDate => T("à jour", "up to date");

    public string LastStatus { get; private set; } = T("démarrage", "starting");
    /// <summary>Un problème mérite l'attention (icône d'alerte).</summary>
    public bool HasProblem { get; private set; }
    /// <summary>Avis d'utilisation des clés de récupération (administrateurs seulement), du plus ancien au plus récent.</summary>
    public IReadOnlyList<NoticeReport> Notices { get; private set; } = [];
    /// <summary>Le dossier est-il ouvert (journal vérifié) ? Sinon le rôle est inconnu.</summary>
    public bool IsOpen => _folder is not null;

    public bool IsAdmin => _folder?.Journal.Current.Member(_folder.MySid)?.Role.IsAdmin() == true;

    /// <summary>Propriétaire du dossier.</summary>
    public bool IsOwner => _folder?.Journal.Current.Member(_folder.MySid)?.Role == Role.Owner;

    /// <summary>Entrée courante du journal (null : dossier pas ouvert).</summary>
    public FolderKeyRecord? Current => _folder?.Journal.Current;
    public event Action? StatusChanged;

    public string MySid => _protector.CurrentUserSid;

    /// <summary>Identité de ce poste pour ce dossier (ouvre aussi les sauvegardes des dossiers personnels).</summary>
    internal IMemberKeyProtector Protector => _protector;
    public IdentityStore Identities => _identities;

    /// <summary>Liste des services épinglée de ce dossier (null : aucune), lue au besoin.</summary>
    public ServiceListRecord? ServicesRecord
    {
        get
        {
            if (_services is null) { try { LoadServices(); } catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { } }
            return _services?.Current;
        }
    }
    /// <summary>Emplacement de la liste des services de ce dossier (elle peut ne pas exister).</summary>
    public string ServicesPath => _servicesPath;
    /// <summary>À signaler : ce qu'ouvre un clic sur la notification, titre, texte.</summary>
    public event Action<NoticeTarget, string, string>? Notify;

    /// <summary>Où en est la synchronisation des fichiers de ce dossier.</summary>
    public SyncActivity Progress => _engine?.Activity ?? SyncActivity.None;

    /// <param name="protector">Null : identité de ce poste (compte du domaine ou identité sans domaine).</param>
    public FolderAgent(FolderLink link, AgentConfig config, IMemberKeyProtector? protector, Action<string> log)
    {
        _link = link;
        _config = config;
        _log = msg => log($"[{link.LocalName}] {msg}");
        LocalPath = Path.Combine(config.Root, link.LocalName);
        _identities = ShareLayout.Identities(config, link.SharePath);
        _protector = protector ?? PcIdentity.For(_identities);
        _ = Task.Run(() => People.Learn(_identities));
        _servicesPath = ShareLayout.ServicesPath(config, link.SharePath);
        _servicesChosen = ShareLayout.ServicesPathChosen(config, link.SharePath, _servicesPath);
        _view = new CloudFilesView(LocalPath, () => _folder is { CanWrite: false }, _log) { NoContentIndex = () => Paranoid };

        try { OpenFolder(); }
        catch (Exception ex) when (ex is IOException && link.FolderId is not null)
        {
            _log("Partage injoignable au démarrage : fichiers disponibles hors ligne seulement (" + ex.Message + ")");
        }
        catch (InvalidDataException ex) when (link.FolderId is not null)
        {
            // Journal refusé (par exemple partage restauré depuis une sauvegarde) : l'agent démarre quand même, pour que
            // le menu propose la réparation ; le passage suivant affiche le problème.
            _log("Journal du dossier refusé au démarrage : " + ex.Message);
        }
        var folderId = _folder?.Journal.Current.FolderId ?? link.FolderId!.Value;
        link.FolderId = folderId;
        _statePath = Path.Combine(AgentConfig.AppData, "etat", folderId + ".json");
        _known = KnownVersions.For(folderId);
        _state = SyncState.Load(_statePath);
        if (_state.Recovered is { } recovered) _log("Attention : " + recovered + ".");
        if (_folder is not null) CreateEngine();

        _root = new SyncRoot(LocalPath, Hydrate, () => Trigger(), _log);
        _log("Déclaration de la racine Cloud Files : " + LocalPath);
        _root.Register(folderId, typeof(FolderAgent).Assembly.GetName().Version?.ToString() ?? "0.1", $"Algosafe - {link.LocalName}",
            Installer.IsInstalledCopy ? NavigationPane.Icon : null);
        _log("Connexion de la racine Cloud Files");
        _root.Connect();
        _log("Racine connectée");
        _ = Task.Run(ApplyContentIndexing);

        _debounce = new System.Threading.Timer(_ => SyncFromTimer(), null, Timeout.Infinite, Timeout.Infinite);
        _timer = new System.Threading.Timer(_ => SyncFromTimer(), null, TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(1));

        _localWatcher = new FileSystemWatcher(LocalPath) { IncludeSubdirectories = true, EnableRaisingEvents = true };
        _localWatcher.Changed += (_, _) => Trigger();
        _localWatcher.Created += (_, _) => Trigger();
        _localWatcher.Deleted += (_, _) => Trigger();
        _localWatcher.Renamed += (_, _) => Trigger();
        if (_folder is not null) WatchShare();
    }

    public FolderLink Link => _link;

    /// <summary>Dossier disponible hors ligne (réglage enregistré par l'appelant).</summary>
    public bool KeepOffline
    {
        get => _link.Offline;
        set
        {
            bool before = Paranoid;
            _link.Offline = value;
            if (_engine is not null) _engine.KeepOffline = value;
            ParanoidChanged(before);
        }
    }

    /// <summary>
    /// Mode parano en vigueur : choisi (réglage enregistré par l'appelant), ou imposé parce que le dossier est disponible
    /// hors ligne sur un disque sans BitLocker (<see cref="ParanoidForced"/>).
    /// </summary>
    public bool Paranoid
    {
        get => _link.Paranoid || ParanoidForced;
        set
        {
            bool before = Paranoid;
            _link.Paranoid = value;
            ParanoidChanged(before);
        }
    }

    /// <summary>Hors ligne sur un disque sans BitLocker : rien en clair n'est gardé (copie chiffrée à la place).</summary>
    public bool ParanoidForced => _link.Offline && !_link.Paranoid && !DiskEncryption.IsProtected(LocalPath, _log);

    private void ParanoidChanged(bool before)
    {
        bool now = Paranoid;
        if (_engine is not null) _engine.Paranoid = now;
        _ = Task.Run(() => { lock (_syncLock) ApplyPinState(); });
        if (now == before) return;
        _ = Task.Run(ApplyContentIndexing);
        if (now) { DropIndex(); _ = Task.Run(() => PurgePlainCopiesNow(ParanoidForced ? "disque sans BitLocker" : "activation")); }
    }

    /// <summary>
    /// État « Toujours conserver sur cet appareil » des fichiers, montré par l'Explorateur sur les icônes : coche verte
    /// pleine pour un dossier disponible hors ligne (en clair sur ce poste), nuage sinon. En mode parano, rien n'est gardé
    /// en clair : pas de coche pleine. Sans partage aussi : ce n'est qu'un marquage local.
    /// </summary>
    private void ApplyPinState()
    {
        try
        {
            if (KeepOffline && !Paranoid)
            {
                int n = _view.PinAll();
                if (n > 0) _log($"« Toujours conserver sur cet appareil » : {n} élément(s) marqué(s).");
            }
            else if (_view.RootPinned)
            {
                _view.UnpinAll();
                _log("Plus disponible hors ligne : « Toujours conserver sur cet appareil » retiré.");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log("État « Toujours conserver » non appliqué : " + ex.Message);
        }
    }

    private void OpenFolder()
    {
        _log("Ouverture du dossier chiffré : " + _link.SharePath);
        LoadServices();
        _folder = SecureFolder.Open(_link.SharePath, _protector, _identities, PinStore.Default(), ServiceVersion,
            n => _log($"Journal du partage plus court que celui vérifié par ce poste (restauration d'une sauvegarde ?) : {n} entrée(s) remise(s) depuis ce poste."));
        _folder.IsKnownVersion = KnownVersion;
        if (_link.FolderId is { } known && known != _folder.Journal.Current.FolderId)
        {
            _folder.Dispose();
            _folder = null;
            throw new InvalidDataException(T("Ce n'est plus le même dossier Algosafe à cet emplacement : retirez-le puis ajoutez-le de nouveau.", "This is no longer the same Algosafe folder at this location: remove it, then add it again."));
        }
    }

    /// <summary>
    /// Version déjà vue par ce poste (état de synchronisation) : elle reste lisible même si son auteur a perdu l'accès
    /// depuis, alors qu'une version apparue ensuite, chiffrée avec une ancienne clé, est refusée.
    /// </summary>
    private bool KnownVersion(Guid id, string tag)
    {
        var state = _state;
        return (state.Items.TryGetValue(id, out var item) && (item.BaseTag == tag || item.ContentTag == tag))
            || (state.Directories.TryGetValue(id, out var dir) && dir.BaseTag == tag)
            || _known?.Contains(id, tag) == true;
    }

    private void Warn(string message)
    {
        if (_servicesWarning == message) return;
        _servicesWarning = message;
        _log(message);
        Notify?.Invoke(NoticeTarget.Services, T("Liste des services", "Service list"), $"{Name} : {message}");
    }

    private void CreateEngine()
    {
        _engine = new SyncEngine(_folder!, _view, _state, Environment.UserName)
        {
            PurgeDelay = TimeSpan.FromMinutes(_config.PurgeMinutes),
            KeepOffline = _link.Offline,
            Paranoid = Paranoid,
            AsideDirectory = Path.Combine(AgentConfig.AppData, "mis-de-cote", _link.FolderId?.ToString() ?? _link.LocalName),
        };
    }

    private void WatchShare()
    {
        try
        {
            // Les partages SMB transmettent les notifications de changement : les autres postes voient vite les nouveautés.
            _shareWatcher = new FileSystemWatcher(_link.SharePath) { IncludeSubdirectories = true, EnableRaisingEvents = true };
            FileSystemEventHandler onChange = (_, e) => { if (!IsMeta(e.FullPath)) Trigger(); };
            _shareWatcher.Changed += onChange;
            _shareWatcher.Created += onChange;
            _shareWatcher.Deleted += onChange;
            _shareWatcher.Renamed += (_, e) => Trigger();
        }
        catch (Exception ex) when (ex is IOException or ArgumentException) { _log("Surveillance du partage indisponible : " + ex.Message); }
    }

    /// <summary>Versions, corbeille et fichiers temporaires de l'agent : pas un changement à synchroniser.</summary>
    private bool IsMeta(string path) =>
        path.Contains(Path.DirectorySeparatorChar + Algosafe.Core.Keys.FolderJournal.MetaDirectory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>Ligne de journal d'une action (sans tiret ni nom vides).</summary>
    /// <summary>Noms masqués dans agent.log (étiquette propre au poste, voir <see cref="LogNames"/>).</summary>
    internal static LogNames Names { get; } = LogNames.Load(Path.Combine(AgentConfig.AppData, "journal-noms.cle"));

    private static string Line(SyncAction a) =>
        $"{a.Kind} : " + string.Join(" — ", new[] { Names.Of(a.Name), Names.InDetail(a.Detail) }.Where(x => !string.IsNullOrEmpty(x)));

    private long Hydrate(Guid fileId, Stream output, bool byAgent)
    {
        if (_engine is { } engine)
        {
            var counted = new CountingStream(output);
            try
            {
                var length = engine.Hydrate(fileId, counted, logOpened: !byAgent).Length;
                // Hors du rappel de Windows : retrouver le nom du compte peut interroger l'annuaire.
                if (!byAgent && engine.OpenElsewhere.TryGetValue(fileId, out var others) && others.Count > 0)
                    Task.Run(() => Notify?.Invoke(NoticeTarget.OpenElsewhere, T("Fichier déjà ouvert ailleurs", "File already open elsewhere"),
                        T($"Ce fichier est ouvert par {string.Join(", ", others.Select(m => Who(m)))} depuis {others[0].At.ToLocalTime():HH:mm}. "
                        + "Pour éviter une copie en conflit, attendez qu'il soit fermé avant de le modifier.",
                        $"This file is open by {string.Join(", ", others.Select(m => Who(m)))} since {others[0].At.ToLocalTime():HH:mm}. "
                        + "To avoid a conflict copy, wait until it is closed before editing it.")));
                return length;
            }
            // Partage perdu depuis le dernier passage : en mode parano hors ligne, la copie chiffrée prend le relais,
            // seulement si rien n'a encore été transmis à Windows.
            catch (IOException ex) when (counted.Written == 0 && MirrorEngine() is not null)
            {
                _log("Partage injoignable à l'ouverture, lecture depuis la copie chiffrée : " + ex.Message);
            }
        }
        return (MirrorEngine() ?? throw new IOException(T("Partage injoignable : ce fichier n'est pas disponible hors ligne.", "Share unreachable: this file is not available offline."))).Hydrate(fileId, output, logOpened: !byAgent).Length;
    }

    private sealed class CountingStream(Stream inner) : Stream
    {
        public long Written { get; private set; }
        public override void Write(byte[] buffer, int offset, int count) { inner.Write(buffer, offset, count); Written += count; }
        public override void Write(ReadOnlySpan<byte> data) { inner.Write(data); Written += data.Length; }
        public override void Flush() => inner.Flush();
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    /// <summary>Regroupe les rafales de changements (enregistrement Office…) en un seul passage.</summary>
    private void Trigger() => _debounce.Change(TimeSpan.FromSeconds(3), Timeout.InfiniteTimeSpan);

    /// <summary>Passage déclenché par une minuterie : ignoré si un passage est déjà en cours.</summary>
    private void SyncFromTimer()
    {
        if (!Monitor.TryEnter(_syncLock)) return;
        try { Run(); }
        // Une exception sortie d'une minuterie arrêterait l'agent : elle est notée, le passage suivant réessaie.
        catch (Exception ex) { _log("Passage interrompu : " + ex); }
        finally { Monitor.Exit(_syncLock); }
    }

    /// <summary>Passage demandé explicitement : attend la fin d'un passage en cours.</summary>
    public void SyncNow()
    {
        lock (_syncLock) Run();
    }

    private IProgress<Algosafe.Core.Text.WorkProgress>? _offlineProgress;
    private CancellationToken _offlineCancel;
    private int _lastDownloaded;

    /// <summary>
    /// Passage qui télécharge le dossier pour le hors ligne, avec son avancement (fenêtre de progression). Arrêt demandé :
    /// les fichiers pas encore téléchargés restent des espaces réservés. Renvoie le nombre de fichiers téléchargés.
    /// </summary>
    public int MakeAvailableOffline(IProgress<Algosafe.Core.Text.WorkProgress> progress, CancellationToken cancel)
    {
        lock (_syncLock)
        {
            _offlineProgress = progress;
            _offlineCancel = cancel;
            try
            {
                Run();
                return _lastDownloaded;
            }
            finally
            {
                _offlineProgress = null;
                _offlineCancel = default;
                if (_engine is { } engine) { engine.OfflineProgress = null; engine.OfflineCancel = default; }
            }
        }
    }

    private void Run()
    {
        try
        {
            if (_disposed) return;
            if (_removingHere) { HasProblem = false; LastStatus = T("retrait du chiffrement en cours", "removing encryption"); return; }
            if (CheckDecryption()) return;
            ApplyPinState();
            Connect();
            if (CheckPlace()) return;
            MaintainFolder();
            _engine!.OfflineProgress = _offlineProgress;
            _engine.OfflineCancel = _offlineCancel;
            var actions = _engine.Reconcile();
            AfterReconcile();
            _lastDownloaded = actions.Count(a => a.Kind == SyncActionKind.Downloaded);
            Report(actions);
            UpdateStatus(actions);
            // En fin de passage seulement : les changements locaux sont partis avant un éventuel renommage.
            CheckName();
        }
        catch (UnauthorizedAccessException ex) when (ex is Algosafe.Core.Keys.NotAMemberException or Algosafe.Core.Keys.AccessEndedException)
        {
            // Retiré du dossier par un administrateur, ou accès temporaire terminé : plus rien n'est synchronisé.
            HasProblem = true;
            LastStatus = ex is Algosafe.Core.Keys.AccessEndedException ? T("accès terminé", "access ended") : T("vous n'êtes plus membre", "you are no longer a member");
            _log("Synchronisation impossible : " + ex.Message);
            ClearAfterAccessLoss(ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShareUnreachable(ex);
        }
        catch (InvalidDataException ex) when (AcceptProviderReplacement())
        {
            HasProblem = false;
            LastStatus = T("liste d'accès modifiée en même temps sur deux postes : réunion en cours", "access list changed on two PCs at once: merging");
            _log("Journal remplacé par le stockage en ligne (" + ex.Message + ") : entrées de ce poste gardées pour être réunies.");
        }
        catch (InvalidDataException ex) when (_link.FolderId is { } id && ChainCopies.CanRestore(PinStore.Default(), id.ToString())
            && ChainCopies.DivergentEntries(PinStore.Default(), id.ToString(), FolderJournal.JournalDirectory(_link.SharePath)).Count > 0)
        {
            HasProblem = true;
            JournalRepairNeeded = true;
            LastStatus = T("journal de clés différent de celui vérifié par ce poste : un administrateur doit choisir", "key journal differs from the one verified by this PC: an administrator must choose");
            _log("Synchronisation impossible : " + ex.Message);
        }
        catch (Exception ex)
        {
            HasProblem = true;
            LastStatus = T("erreur", "error");
            _log("Synchronisation impossible : " + ex);
        }
        finally
        {
            LastSync = DateTimeOffset.Now;
            StatusChanged?.Invoke();
        }
    }

    /// <summary>Partage joignable : (ré)ouvre le dossier au besoin et vérifie l'accès de ce poste.</summary>
    private void Connect()
    {
        SyncRemote(force: false);
        // Dossier du partage disparu (renommé ?) : surtout ne pas prendre ses fichiers pour supprimés.
        if (!System.IO.Directory.Exists(_link.SharePath))
            throw new DirectoryNotFoundException(T("Dossier du partage introuvable.", "Share folder not found."));
        ShareMissing = false;
        MovedCopies = [];
        if (_engine is null)
        {
            OpenFolder();
            CreateEngine();
            WatchShare();
            _log("Partage de nouveau joignable.");
        }
        SetAsideJournalCopies();
        RefreshIfJournalChanged();
        _folder!.RequireAccess();
        _accessLost = false;
        ApplyFleetMoveControl();
    }

    /// <summary>Avant la synchronisation des fichiers : journal, liste des services, liste d'accès, droits et vue du partage.</summary>
    private void MaintainFolder()
    {
        MergeLostBranches();
        ApplyServiceList();
        CheckServicesHead();
        RemoveExpiredMembers();
        RemoveOutOfDomainMembers();
        UpgradeToPostQuantum();
        AcceptInvitationAnswers();
        WarnOwnExpiry();
        ApplyAcl();
        WatchShareShortcut();
        TidyShareView();
    }

    /// <summary>Après la synchronisation des fichiers : état, copie chiffrée, rechiffrement, contrôles et index.</summary>
    private void AfterReconcile()
    {
        AdoptProviderCopies();
        SyncRemote(force: true);
        _engine!.SaveState(_statePath);
        RememberCurrentVersions();
        JournalRepairNeeded = false;
        UpdateMirror();
        ReencryptAfterRemoval();
        WarnOpenedTogether();
        CheckNotices();
        Conflicts = Algosafe.Core.Sync.Conflicts.Find(_folder!.List());
        CheckPlainFiles();
        CheckBackupAge();
        CheckOwnKey();
        PurgeTrash();
        ScheduleIndexing();
    }

    /// <summary>Journal des actions du passage et bulles : conflits, versions refusées, suppressions suspectes, anciennes versions.</summary>
    private void Report(List<SyncAction> actions)
    {
        foreach (var a in actions.Where(a => a.Kind != SyncActionKind.Skipped))
            _log(Line(a));
        foreach (var c in actions.Where(a => a.Kind == SyncActionKind.Conflict))
            Notify?.Invoke(NoticeTarget.Conflicts, T("Conflit de modification", "Edit conflict"), $"{c.Name} : {c.Detail}");
        // Version refusée (signée par un lecteur, fichier altéré) : prévenir une fois par fichier.
        foreach (var r in actions.Where(a => a.Detail == SyncEngine.RejectedText && _rejectedSeen.Add(a.Name)))
            Notify?.Invoke(NoticeTarget.Refused, T("Version refusée", "Version refused"), T($"{r.Name} : une version déposée sur le partage n'est pas valide (signée par une personne sans droit d'écriture, ou altérée). La version précédente reste sur ce poste.", $"{r.Name}: a version put on the share is not valid (signed by a person without write rights, or altered). The previous version stays on this PC.")
                + (IsAdmin ? T(" Vous êtes administrateur : vérifiez qui a modifié ce fichier.", " You are an administrator: check who modified this file.") : ""));
        if (_engine!.HeldDeletions > 0 && _engine.HeldDeletions != _heldNotified)
            Notify?.Invoke(NoticeTarget.HeldDeletions, T("Suppressions suspectes sur le partage", "Suspicious deletions on the share"),
                T($"{_engine.HeldDeletions} élément(s) de « {Name} » ont disparu du partage sans passer par la corbeille d'Algosafe "
                + "(suppression directe sur le serveur, droits modifiés, ou rançongiciel). Ils restent sur ce poste. "
                + "Menu Algosafe > ce dossier > « Suppressions suspectes » pour décider.",
                $"{_engine.HeldDeletions} item(s) of \"{Name}\" disappeared from the share without going through the Algosafe recycle bin "
                + "(direct deletion on the server, rights changed, or ransomware). They stay on this PC. "
                + "Algosafe menu > this folder > \"Suspicious deletions\" to decide."));
        _heldNotified = _engine.HeldDeletions;
        if (_engine.HeldLocalDeletions > 0 && _engine.HeldLocalDeletions != _heldLocalNotified)
            Notify?.Invoke(NoticeTarget.HeldLocalDeletions, T("Suppressions sur ce poste", "Deletions on this PC"),
                T($"{_engine.HeldLocalDeletions} élément(s) de « {Name} » ont disparu de ce poste d'un coup. Ils ne sont pas supprimés "
                + "du partage tant que vous n'avez pas confirmé. Menu Algosafe > ce dossier > « Suppressions sur ce poste » pour décider.",
                $"{_engine.HeldLocalDeletions} item(s) of \"{Name}\" disappeared from this PC at once. They are not deleted "
                + "from the share until you confirm. Algosafe menu > this folder > \"Deletions on this PC\" to decide."));
        _heldLocalNotified = _engine.HeldLocalDeletions;
        if (_engine.HeldModifications > 0 && _engine.HeldModifications != _heldModifiedNotified)
            Notify?.Invoke(NoticeTarget.HeldModifications, T("Beaucoup de fichiers modifiés d'un coup", "Many files changed at once"),
                T($"{_engine.HeldModifications} fichier(s) de « {Name} » ont été modifiés sur ce poste d'un coup (rançongiciel ?). Ils ne sont pas "
                + "envoyés sur le partage tant que vous n'avez pas confirmé. Menu Algosafe > ce dossier > « Modifications en attente » pour décider.",
                $"{_engine.HeldModifications} file(s) of \"{Name}\" were changed on this PC at once (ransomware?). They are not "
                + "sent to the share until you confirm. Algosafe menu > this folder > \"Pending changes\" to decide."));
        _heldModifiedNotified = _engine.HeldModifications;
        int replayed = _engine.ReplayedFiles.Count;
        if (replayed > 0 && replayed != _replayedNotified)
            Notify?.Invoke(NoticeTarget.OlderVersions, T("Anciennes versions remises sur le partage", "Old versions put back on the share"),
                T($"{replayed} fichier(s) de « {Name} » ont été remplacés sur le partage par une version plus ancienne que celle déjà reçue par ce poste : "
                + "elle est refusée. Menu Algosafe > ce dossier > « Versions plus anciennes refusées » pour décider.",
                $"{replayed} file(s) of \"{Name}\" were replaced on the share by an older version than the one this PC already received: "
                + "it is refused. Algosafe menu > this folder > \"Older versions refused\" to decide."));
        _replayedNotified = replayed;
    }

    /// <summary>État affiché pour ce dossier après un passage réussi.</summary>
    private void UpdateStatus(List<SyncAction> actions)
    {
        int errors = actions.Count(a => a.Kind == SyncActionKind.Error);
        int pending = actions.Count(a => a.Kind == SyncActionKind.Skipped);
        HasProblem = errors > 0;
        LastStatus = errors > 0 ? T($"{errors} problème(s)", $"{errors} problem(s)") : pending > 0 ? T($"{pending} fichier(s) ouvert(s) en attente", $"{pending} open file(s) waiting")
            : ReencryptPending > 0 ? T($"rechiffrement après un retrait : {ReencryptPending} restant(s)", $"re-encrypting after a removal: {ReencryptPending} left")
            : MergePending > 0 ? T($"réunion de modifications simultanées : {MergePending} élément(s) à rechiffrer", $"merging simultaneous changes: {MergePending} item(s) to re-encrypt")
            : KeepOffline ? (Paranoid ? T("à jour, hors ligne (copie chiffrée)", "up to date, offline (encrypted copy)") : T("à jour, disponible hors ligne", "up to date, available offline")) : UpToDate;
    }

    /// <summary>Partage injoignable : dossier renommé suivi, sinon état « introuvable » ou « injoignable » et règles hors ligne.</summary>
    private void ShareUnreachable(Exception ex)
    {
        if (FollowMovedShare())
        {
            HasProblem = false;
            LastStatus = T("dossier renommé sur le partage : reprise sous son nouveau nom", "folder renamed on the share: resuming under its new name");
            return;
        }
        HasProblem = true;
        ShareMissing = CheckShareMissing();
        LastStatus = MovedCopies.Count > 1 ? T("dossier déplacé sur le partage, plusieurs copies trouvées : choisissez « Changer l'emplacement réseau… »", "folder moved on the share, several copies found: choose \"Change network location…\"")
            : ShareMissing ? T("dossier du partage introuvable (déplacé ?) : « Changer l'emplacement réseau… »", "share folder not found (moved?): \"Change network location…\"")
            : T("partage injoignable", "share unreachable");
        _log("Synchronisation impossible : " + ex);
        ApplyParanoidOffline();
        ApplyOfflineLimit();
    }

    /// <summary>Mode parano sans partage : les fichiers ouverts depuis la copie chiffrée sont effacés une fois fermés.</summary>
    private void ApplyParanoidOffline()
    {
        if (!Paranoid) return;
        var actions = SyncEngine.PurgeOfflineCopies(_view, _state, SyncEngine.ParanoidPurgeDelay, DateTimeOffset.UtcNow, "mode parano");
        foreach (var a in actions) _log(Line(a));
        if (actions.Count > 0) { try { _state.Save(_statePath); } catch (IOException) { } }
    }

    /// <summary>Plus de 7 jours sans partage : les copies en clair non modifiées sont effacées (et la copie chiffrée).</summary>
    private void ApplyOfflineLimit()
    {
        if (_link.OfflineLimit is not { } limit) return; // « sans limite », choisi en connaissance de cause
        if (_state.LastOnline is not { } last || DateTimeOffset.UtcNow - last < limit) return;
        CloseMirror();
        try { if (EncryptedMirror.Delete(MirrorPath)) _log("Copie chiffrée hors ligne effacée (trop longtemps sans partage)."); }
        catch (IOException ex) { _log("Copie chiffrée non effacée : " + ex.Message); }
        var actions = SyncEngine.PurgeOfflineCopies(_view, _state);
        foreach (var a in actions) _log(Line(a));
        if (actions.Count > 0) { try { _state.Save(_statePath); } catch (IOException) { } }
        LastStatus = T($"hors ligne depuis le {last.ToLocalTime():dd/MM}", $"offline since {last.ToLocalTime():dd/MM}");
    }

    public void Dispose()
    {
        _indexStop.Cancel();
        _timer.Dispose();
        _debounce.Dispose();
        _localWatcher.Dispose();
        _shareWatcher?.Dispose();
        // Attendre la fin d'un passage en cours, et empêcher les suivants : retirer le dossier désinscrit ensuite la
        // racine, ce qui efface les espaces réservés. Un passage qui les verrait disparaître les supprimerait du partage.
        lock (_syncLock) _disposed = true;
        try { PurgePlainCopiesNow("arrêt de l'agent"); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        _root.Dispose();
        CloseMirror();
        try { if (_engine is not null) _engine.SaveState(_statePath); else _state.Save(_statePath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log("État de synchronisation non enregistré : " + ex.Message); }
        _folder?.Dispose();
    }
}
