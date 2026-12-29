using System.Diagnostics;
using System.Runtime.InteropServices;
using Algosafe.Core.Keys;
using Algosafe.Core.Sync;
using Microsoft.Win32;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

// Actions du menu d'un dossier : fichiers en clair, versions, journal, confirmations, parano, hors ligne, partage, vérification.
internal sealed partial class TrayApp
{
    /// <summary>Fichiers déposés en clair sur le partage : liste, et chiffrement immédiat pour les rédacteurs.</summary>
    private void ShowPlainFiles(FolderAgent a)
    {
        var list = string.Join("\n", a.PlainFiles.Take(15).Select(p => $"• {p.LogicalPath} ({p.Length:N0} o)")) + (a.PlainFiles.Count > 15 ? T($"\n… et {a.PlainFiles.Count - 15} autre(s)", $"\n… and {a.PlainFiles.Count - 15} more") : "");
        var text = T($"Ces fichiers ont été déposés directement sur le partage de « {a.Name} », sans chiffrement : quiconque a les droits du serveur peut les lire.\n\n{list}", $"These files were put directly on the share of \"{a.Name}\", unencrypted: anyone with rights on the server can read them.\n\n{list}");
        if (!a.CanWrite) { MessageBox.Show(text + T("\n\nVous êtes lecteur : prévenez un rédacteur ou un administrateur du dossier.", "\n\nYou are a reader: tell an editor or an administrator of the folder."), "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
        if (MessageBox.Show(text + T("\n\nLes chiffrer maintenant et retirer les copies en clair du partage ?", "\n\nEncrypt them now and remove the plaintext copies from the share?"), "Algosafe", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        HashSet<string>? skip;
        try
        {
            skip = CheckWriteAccess(a.Name, (_, _) =>
                [new AccessItem(a.Link.SharePath, "", AccessItemKind.Root), .. a.PlainFiles.Select(p => new AccessItem(p.PhysicalPath, p.LogicalPath, AccessItemKind.File))]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log($"[{a.Name}] Contrôle des droits : {ex.GetType().Name} (0x{ex.HResult:X8})");
            MessageBox.Show(T("Vérification des droits impossible : ", "Could not check the rights: ") + ex.Message, "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (skip is null) return;
        WorkProgressForm.Start(T($"Chiffrement des fichiers en clair de « {a.Name} »", $"Encrypting the plaintext files of \"{a.Name}\""),
            T("Vous pouvez arrêter à tout moment : les fichiers déjà chiffrés le restent, les autres restent en clair et pourront être repris.",
              "You can stop at any time: files already encrypted stay encrypted, the others stay unencrypted and can be taken again."), f =>
        {
            try
            {
                var r = a.EncryptPlainFiles(f.Display, f.Token, skip);
                if (r.Failed.Count == 0 && r.NotDone == 0 && r.Skipped == 0)
                {
                    _ui.Post(_ => Announce(T($"Fichiers en clair de « {a.Name} »", $"Unencrypted files of \"{a.Name}\""), T($"{r.Encrypted} fichier(s) chiffré(s) et retiré(s) du partage.", $"{r.Encrypted} file(s) encrypted and removed from the share."), ToolTipIcon.Info, () => OpenTarget(a, NoticeTarget.Folder)), null);
                    return;
                }
                var failed = string.Join("\n", r.Failed.Take(10).Select(x => $"• {x.Path} : {x.Reason}")) + (r.Failed.Count > 10 ? T($"\n… et {r.Failed.Count - 10} autre(s)", $"\n… and {r.Failed.Count - 10} more") : "");
                var text = T($"{r.Encrypted} fichier(s) chiffré(s) et retiré(s) du partage.", $"{r.Encrypted} file(s) encrypted and removed from the share.")
                    + (r.Skipped > 0 ? T($"\n{r.Skipped} laissé(s) en clair à votre demande (droits insuffisants ou fichier ouvert).", $"\n{r.Skipped} left unencrypted at your request (insufficient rights or open file).") : "")
                    + (r.NotDone > 0 ? T($"\n{r.NotDone} fichier(s) pas encore traité(s) (arrêt demandé) : ils restent en clair.", $"\n{r.NotDone} file(s) not processed yet (stopped): they stay unencrypted.") : "")
                    + (r.Failed.Count > 0 ? T($"\n\n{r.Failed.Count} fichier(s) restent en clair, rien n'est perdu :\n{failed}\n\nUn fichier ouvert ailleurs pourra être repris plus tard. Si le serveur refuse l'effacement, demandez au service informatique le droit de supprimer dans ce dossier, puis relancez.",
                                            $"\n\n{r.Failed.Count} file(s) stay unencrypted, nothing is lost:\n{failed}\n\nA file open elsewhere can be taken again later. If the server refuses the deletion, ask IT for the right to delete in this folder, then try again.") : "");
                _ui.Post(_ => MessageBox.Show(text, "Algosafe", MessageBoxButtons.OK, r.Failed.Count > 0 ? MessageBoxIcon.Warning : MessageBoxIcon.Information), null);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                _log($"[{a.Name}] Chiffrement des fichiers en clair : {ex}");
                _ui.Post(_ => MessageBox.Show(T("Chiffrement impossible : ", "Encryption failed: ") + ex.Message, "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning), null);
            }
        }, _ => { }, canStop: true);
    }

    /// <summary>Dossier Algosafe chiffré par erreur dans celui-ci : explication, puis remise en place sur le partage.</summary>
    internal void PutBackNested(FolderAgent a, NestedFolderRepair.Nested n)
    {
        var target = NestedFolderRepair.TargetOf(a.Link.SharePath, n.LogicalPath);
        var text = T($"Le dossier Algosafe « {n.LogicalPath} » était rangé dans « {a.Name} » quand celui-ci a été chiffré : ses fichiers (déjà chiffrés) ont été chiffrés une seconde fois ici et retirés de leur place, ce qui le rend injoignable. Rien n'est perdu.\n\n"
                   + $"Algosafe va remettre ses {n.Files:N0} fichier(s) ({n.Bytes:N0} o) tels quels dans :\n{target}\n\npuis mettre la copie de « {a.Name} » dans sa corbeille. Le dossier redevient joignable avec sa propre liste d'accès.\n\nContinuer ?",
                     $"The Algosafe folder \"{n.LogicalPath}\" was inside \"{a.Name}\" when that one was encrypted: its files (already encrypted) were encrypted a second time here and removed from their place, which makes it unreachable. Nothing is lost.\n\n"
                   + $"Algosafe will put its {n.Files:N0} file(s) ({n.Bytes:N0} B) back as they were in:\n{target}\n\nthen put the copy in \"{a.Name}\" in its recycle bin. The folder becomes reachable again with its own access list.\n\nContinue?");
        if (!a.CanWrite) { MessageBox.Show(text.Split("\n\n")[0] + T("\n\nVous êtes lecteur : prévenez un rédacteur ou un administrateur du dossier.", "\n\nYou are a reader: tell an editor or an administrator of the folder."), "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
        if (MessageBox.Show(text, "Algosafe", MessageBoxButtons.YesNo, MessageBoxIcon.Information) != DialogResult.Yes) return;
        WorkProgressForm.Start(T($"Remise en place de « {n.LogicalPath} »", $"Putting back \"{n.LogicalPath}\""),
            T("Si vous arrêtez, rien n'est perdu : relancez plus tard.", "If you stop, nothing is lost: try again later."), f =>
        {
            try
            {
                var r = a.PutBackNested(n, f.Display, f.Token);
                var msg = r.Trashed
                    ? T($"« {n.LogicalPath} » est de nouveau à sa place ({r.Restored:N0} fichier(s)). S'il était relié à ce poste, il redevient joignable au prochain passage ; sinon, ajoutez-le avec « Ajouter un dossier existant ».",
                        $"\"{n.LogicalPath}\" is back in its place ({r.Restored:N0} file(s)). If it was linked on this PC, it becomes reachable at the next pass; otherwise, add it with \"Add an existing folder\".")
                    : T($"{r.Restored:N0} fichier(s) remis en place, {r.Failed.Count} échec(s) ; la copie de « {a.Name} » est gardée, vous pouvez relancer.", $"{r.Restored:N0} file(s) put back, {r.Failed.Count} failure(s); the copy in \"{a.Name}\" is kept, you can try again.")
                      + string.Concat(r.Failed.Take(10).Select(x => $"\n• {x.Path} : {x.Reason}"));
                _ui.Post(_ => MessageBox.Show(msg, "Algosafe", MessageBoxButtons.OK, r.Trashed ? MessageBoxIcon.Information : MessageBoxIcon.Warning), null);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
            {
                _log($"[{a.Name}] Remise en place d'un dossier rangé dedans : {ex.GetType().Name} (0x{ex.HResult:X8})");
                _ui.Post(_ => MessageBox.Show(T("Remise en place impossible : ", "Could not put it back: ") + ex.Message, "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning), null);
            }
        }, _ => { }, canStop: true);
    }

    /// <summary>Choix d'un fichier du dossier local, puis ses versions précédentes.</summary>
    private void ShowVersions(FolderAgent a)
    {
        using var pick = new OpenFileDialog
        {
            Title = T($"Fichier de « {a.Name} » dont voir les versions", $"File of \"{a.Name}\" whose versions to show"),
            InitialDirectory = a.LocalPath, RestoreDirectory = true, CheckFileExists = true, DereferenceLinks = false,
        };
        if (pick.ShowDialog() != DialogResult.OK) return;
        var id = a.FileIdOf(pick.FileName);
        if (id is null)
        {
            MessageBox.Show(T($"Ce fichier n'appartient pas à « {a.Name} », ou n'est pas encore envoyé sur le partage.", $"This file does not belong to \"{a.Name}\", or has not been sent to the share yet."), "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        using var f = new VersionsForm(a, id.Value, Path.GetFileName(pick.FileName));
        f.ShowDialog();
    }

    /// <summary>Garde-fou : des éléments ont disparu du partage sans passer par la corbeille d'Algosafe.</summary>
    /// <summary>
    /// Journal du partage différent de celui vérifié par ce poste (partage restauré, puis modifié avant qu'un poste à jour
    /// ne le complète). L'administrateur choisit : remettre le journal de ce poste (recommandé : un retrait perdu dans la
    /// restauration reste valable) ou garder celui du partage.
    /// </summary>
    private void RepairJournal(FolderAgent a)
    {
        IReadOnlyList<FolderKeyRecord> divergent;
        try { divergent = a.DivergentJournalEntries(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            MessageBox.Show(ex.Message, "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        var lines = string.Join("\n", divergent.Select(e => T(
            $"  • entrée {e.Sequence}, {e.Timestamp.ToLocalTime():dd/MM/yyyy HH:mm}, par {People.Name(e.AuthorSid)}, membres : {string.Join(", ", e.Members.Select(m => $"{People.Name(m.Sid)} ({m.Role.ToDisplay()})"))}",
            $"  • entry {e.Sequence}, {e.Timestamp.ToLocalTime():dd/MM/yyyy HH:mm}, by {People.Name(e.AuthorSid)}, members: {string.Join(", ", e.Members.Select(m => $"{People.Name(m.Sid)} ({m.Role.ToDisplay()})"))}")));
        var text = T($"Le journal de clés de « {a.Name} » sur le partage n'est plus celui que ce poste a vérifié. Cela arrive quand le partage est restauré "
            + "depuis une sauvegarde puis modifié. Modifications du partage que ce poste ne connaît pas :\n\n" + lines + "\n\n"
            + "Oui : remettre le journal de ce poste (recommandé). Les modifications ci-dessus sont mises de côté et sont à refaire ; "
            + "un retrait perdu dans la restauration reste valable.\n"
            + "Non : garder le journal du partage sur ce poste. Les modifications que seul ce poste connaissait (un retrait, par exemple) sont perdues "
            + "et sont à refaire ; les autres postes à jour devront faire le même choix.",
            $"The key journal of \"{a.Name}\" on the share is no longer the one this PC verified. This happens when the share is restored "
            + "from a backup and then changed. Changes on the share that this PC does not know:\n\n" + lines + "\n\n"
            + "Yes: put back this PC's journal (recommended). The changes above are set aside and must be redone; "
            + "a removal lost in the restore stays in force.\n"
            + "No: keep the share's journal on this PC. Changes only this PC knew (a removal, for example) are lost "
            + "and must be redone; the other up-to-date PCs will have to make the same choice.");
        var choice = MessageBox.Show(text, "Algosafe", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button3);
        if (choice == DialogResult.Cancel) return;
        Task.Run(() =>
        {
            try
            {
                if (choice == DialogResult.Yes) a.RestoreJournal(); else a.KeepShareJournal();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
            {
                _log($"[{a.Name}] Réparation du journal : {ex}");
                MessageBox.Show(ex.Message, "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        });
    }

    private void ConfirmRecovery(FolderAgent a)
    {
        if (a.PendingRecovery is not { } pending) return;
        var text = T($"« {a.Name} » : {pending}\n\n"
            + "Les détenteurs des clés de récupération peuvent ouvrir tout le dossier. Ce changement vient de la liste des services "
            + "(nouveau responsable, nouvelle clé de dernier recours…). Vérifiez-le de vive voix auprès du responsable des services, "
            + "empreinte comprise.\n\nAppliquer ces clés de récupération à ce dossier ?",
            $"\"{a.Name}\": {pending}\n\n"
            + "Holders of recovery keys can open the whole folder. This change comes from the department list "
            + "(new manager, new last-resort key…). Check it in person with the head of departments, fingerprint included.\n\n"
            + "Apply these recovery keys to this folder?");
        if (MessageBox.Show(text, "Algosafe", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        Task.Run(() =>
        {
            try { a.ConfirmRecovery(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { _log($"[{a.Name}] Clés de récupération : {ex}"); }
        });
    }

    private void ConfirmOlder(FolderAgent a)
    {
        var text = T($"{a.ReplayedFiles} fichier(s) de « {a.Name} » ont été remplacés sur le partage par une version plus ancienne que celle déjà reçue par ce poste.\n\n"
            + "Causes possibles : serveur restauré depuis une sauvegarde, ou quelqu'un qui a remis une ancienne version hors d'Algosafe pour faire revenir un ancien contenu.\n"
            + "Tant que vous ne confirmez pas, ces versions sont refusées (un rédacteur qui a la dernière version sur son poste la renvoie automatiquement).\n\n"
            + "Accepter ces versions plus anciennes ?\n\nOui : seulement si le serveur a été restauré.\nNon : les refuser et prévenir un administrateur du dossier.",
            $"{a.ReplayedFiles} file(s) of \"{a.Name}\" were replaced on the share by an older version than the one this PC already received.\n\n"
            + "Possible causes: server restored from a backup, or someone who put an old version back outside Algosafe to bring back old content.\n"
            + "Until you confirm, these versions are refused (an editor who has the latest version on their PC sends it back automatically).\n\n"
            + "Accept these older versions?\n\nYes: only if the server was restored.\nNo: refuse them and tell an administrator of the folder.");
        if (MessageBox.Show(text, "Algosafe", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        Task.Run(() =>
        {
            try { a.AcceptOlderVersions(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log($"[{a.Name}] Versions plus anciennes : {ex}"); }
        });
    }

    internal void ConfirmModifications(FolderAgent a)
    {
        var text = T($"{a.HeldModifications} fichier(s) de « {a.Name} » ont été modifiés sur ce poste d'un coup.\n\n"
            + "Si vous n'avez pas fait ces modifications vous-même (remplacement en série, retour d'une longue période hors ligne…), "
            + "c'est peut-être un rançongiciel : ouvrez un de ces fichiers pour vérifier. Pour l'instant, rien n'est envoyé sur le partage.\n\n"
            + "Ces modifications sont-elles normales ?\n\n"
            + "Oui : les envoyer sur le partage.\n"
            + "Non : remettre la version du partage ; les fichiers de ce poste sont mis de côté dans " + (a.AsideDirectory ?? "") + ".\n"
            + "Annuler : décider plus tard (rien n'est envoyé).",
            $"{a.HeldModifications} file(s) of \"{a.Name}\" were changed on this PC at once.\n\n"
            + "If you did not make these changes yourself (bulk replace, coming back from a long time offline…), "
            + "it may be ransomware: open one of these files to check. For now, nothing is sent to the share.\n\n"
            + "Are these changes normal?\n\n"
            + "Yes: send them to the share.\n"
            + "No: put back the share's version; this PC's files are set aside in " + (a.AsideDirectory ?? "") + ".\n"
            + "Cancel: decide later (nothing is sent).");
        var answer = MessageBox.Show(text, "Algosafe", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
        if (answer == DialogResult.Cancel) return;
        Task.Run(() =>
        {
            try { a.DecideModifications(send: answer == DialogResult.Yes); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log($"[{a.Name}] Modifications en attente : {ex}"); }
        });
    }

    /// <summary>« Remettre le dossier à une date… » : après un rançongiciel ou une grosse erreur, pour tout le dossier.</summary>
    private void RollbackFolder(FolderAgent a)
    {
        using var dlg = new RollbackDialog(a);
        if (dlg.ShowDialog() != DialogResult.OK || dlg.Plan is not { } plan) return;
        string text = "";
        var icon = MessageBoxIcon.Information;
        WorkProgressForm.Start(T($"« {a.Name} » remis à une date", $"\"{a.Name}\" put back to a date"),
            T("Les versions de cette date sont remises et les éléments supprimés depuis sortent de la corbeille. Rien n'est détruit.",
              "The versions of that date are put back and the items deleted since come out of the recycle bin. Nothing is destroyed."),
            f =>
            {
                try
                {
                    var problems = a.ApplyRollback(plan, (done, total) =>
                    {
                        if (done < total) f.Display.Report(new Core.Text.WorkProgress(done, total, done, total));
                        else f.Display.Step(T("Synchronisation de ce poste…", "Synchronising this PC…"));
                    });
                    text = FolderRollback.Describe(plan);
                    if (problems.Count > 0)
                    {
                        icon = MessageBoxIcon.Warning;
                        text += T($"\n\n{problems.Count} problème(s) :\n", $"\n\n{problems.Count} problem(s):\n") + string.Join("\n", problems.Take(10).Select(p => "• " + p));
                    }
                }
                catch (Exception ex) { text = T("Interrompu : ", "Interrupted: ") + ex.Message; icon = MessageBoxIcon.Warning; }
            }, _ => MessageBox.Show(text, $"Algosafe : {a.Name}", MessageBoxButtons.OK, icon));
    }

    internal void ConfirmHeldLocal(FolderAgent a)
    {
        var text = T($"{a.HeldLocalDeletions} élément(s) de « {a.Name} » ont disparu de ce poste d'un coup.\n\n"
            + "Causes possibles : suppression par erreur, Algosafe réinstallé, ou dossier retiré puis remis sur ce poste.\n"
            + "Pour l'instant, ils sont toujours sur le partage, pour tout le monde.\n\n"
            + "Voulez-vous vraiment les supprimer pour tout le monde ?\n\n"
            + "Oui : les mettre dans la corbeille du dossier (90 jours), pour tout le monde.\n"
            + "Non : les remettre sur ce poste depuis le partage.\n"
            + "Annuler : décider plus tard (rien ne change).",
            $"{a.HeldLocalDeletions} item(s) of \"{a.Name}\" disappeared from this PC at once.\n\n"
            + "Possible causes: deleted by mistake, Algosafe reinstalled, or folder removed then added back on this PC.\n"
            + "For now, they are still on the share, for everyone.\n\n"
            + "Do you really want to delete them for everyone?\n\n"
            + "Yes: move them to the folder's recycle bin (90 days), for everyone.\n"
            + "No: put them back on this PC from the share.\n"
            + "Cancel: decide later (nothing changes).");
        var answer = MessageBox.Show(text, "Algosafe", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
        if (answer == DialogResult.Cancel) return;
        Task.Run(() =>
        {
            try { a.DecideLocalDeletions(deleteFromShare: answer == DialogResult.Yes); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log($"[{a.Name}] Suppressions sur ce poste : {ex}");
            }
        });
    }

    private void ConfirmHeld(FolderAgent a)
    {
        var text = T($"{a.HeldDeletions} élément(s) de « {a.Name} » ont disparu du partage sans passer par la corbeille d'Algosafe.\n\n"
            + "Causes possibles : suppression directe sur le serveur, droits NTFS modifiés par erreur, restauration incomplète, ou rançongiciel.\n"
            + "Tant que vous ne confirmez pas, ils restent sur ce poste (les fichiers jamais ouverts restent des espaces réservés : "
            + "leur contenu est à récupérer dans une sauvegarde).\n\n"
            + "Ces suppressions étaient-elles voulues ?\n\nOui : les supprimer aussi de ce poste.\nNon : les garder et prévenir un administrateur du dossier.",
            $"{a.HeldDeletions} item(s) of \"{a.Name}\" disappeared from the share without going through the Algosafe recycle bin.\n\n"
            + "Possible causes: direct deletion on the server, NTFS rights changed by mistake, incomplete restore, or ransomware.\n"
            + "Until you confirm, they stay on this PC (files never opened remain placeholders: "
            + "their content must be recovered from a backup).\n\n"
            + "Were these deletions intended?\n\nYes: delete them from this PC too.\nNo: keep them and tell an administrator of the folder.");
        if (MessageBox.Show(text, "Algosafe", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        Task.Run(() =>
        {
            try { a.ConfirmDeletions(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log($"[{a.Name}] Confirmation des suppressions : {ex}");
            }
        });
    }

    private void SetParanoid(FolderAgent a, bool on)
    {
        if (on && MessageBox.Show(
                T("Mode parano pour « " + a.Name + " » :\n\n" +
                "• un fichier n'est déchiffré qu'à l'ouverture, et effacé de ce poste 2 minutes après sa fermeture (au lieu d'une heure) ;\n" +
                "• « Toujours conserver sur cet appareil » n'a plus d'effet ;\n" +
                "• « Disponible hors ligne » garde une copie chiffrée du dossier sur ce poste au lieu des fichiers en clair : sans réseau, " +
                "les fichiers s'ouvrent depuis cette copie (un peu plus lentement) ;\n" +
                "• au verrouillage de la session et à l'arrêt de l'agent, les copies en clair fermées sont effacées.\n\n" +
                "Un fichier modifié reste sur le poste jusqu'à son envoi. Activer ?",
                "Paranoid mode for \"" + a.Name + "\":\n\n" +
                "• a file is decrypted only when opened, and erased from this PC 2 minutes after it is closed (instead of one hour);\n" +
                "• \"Always keep on this device\" no longer has any effect;\n" +
                "• \"Available offline\" keeps an encrypted copy of the folder on this PC instead of plaintext files: without network, " +
                "files open from this copy (a little more slowly);\n" +
                "• when the session is locked and when the agent stops, closed plaintext copies are erased.\n\n" +
                "A modified file stays on the PC until it is sent. Turn on?"),
                "Algosafe", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) { Refresh(); return; }
        a.Paranoid = on;
        SaveConfig();
        _log($"[{a.Name}] Mode parano : {(on ? "oui" : "non")}");
        Task.Run(() => { a.SyncNow(); if (on) a.PurgePlainCopiesNow("activation"); });
        Refresh();
    }

    /// <summary>Durée hors ligne ; « sans limite » seulement après l'avertissement de la maquette.</summary>
    private void SetOfflineDays(FolderAgent a, int? days)
    {
        if (days == 0 && MessageBox.Show(
                T("À savoir avant de supprimer la limite :\n\nSi quelqu'un vous retire l'accès, ce poste ne le saura qu'à votre prochaine connexion au partage. " +
                "En cas de vol du poste, les fichiers gardés ici ne sont protégés que par votre session Windows et BitLocker.\n\nSupprimer la limite pour « " + a.Name + " » ?",
                "Before removing the limit:\n\nIf someone removes your access, this PC will only know at your next connection to the share. " +
                "If the PC is stolen, the files kept here are only protected by your Windows session and BitLocker.\n\nRemove the limit for \"" + a.Name + "\"?"),
                "Algosafe", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        a.Link.OfflineDays = days;
        SaveConfig();
        _log($"[{a.Name}] Durée hors ligne : {a.Link.OfflineLabel}");
        Refresh();
    }

    /// <summary>
    /// Qui peut certifier les identités pour ce dossier : installateurs des réglages du parc et responsables de la liste des
    /// services, tels qu'épinglés sur ce poste (aucun si rien n'est épinglé : l'empreinte reste alors demandée).
    /// </summary>
    private CertificationTrust CertificationTrustFor(FolderAgent a)
    {
        Algosafe.Core.Fleet.FleetRecord? fleet = null;
        try { fleet = Algosafe.Agent.FleetService.Load(_config)?.Current; }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { _log("[Certification] Réglages du parc illisibles : " + ex.Message); }
        return new CertificationTrust(fleet, a.ServicesRecord);
    }

    private void ShowShare(FolderAgent a)
    {
        try
        {
            using var form = new ShareForm(a.Name, a.Access(), a.MySid, () => Task.Run(a.SyncNow), CertificationTrustFor(a));
            form.ShowDialog();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            MessageBox.Show(T("Liste d'accès indisponible : ", "Access list unavailable: ") + ex.Message, "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    /// <summary>
    /// Empreinte de la clé de signature de l'utilisateur, à lire de vive voix à l'administrateur qui l'ajoute.
    /// Si l'utilisateur n'a pas encore de clé, elle est créée dans l'annuaire du partage (aucun droit particulier).
    /// </summary>
    /// <summary>Vérification complète en arrière-plan ; le résultat s'affiche à la fin (problèmes détaillés dans le journal).</summary>
    private void VerifyFolder(FolderAgent a)
    {
        // Fenêtre d'avancement (masquable) : la vérification relit tout le dossier et peut durer longtemps.
        string text = "";
        var icon = MessageBoxIcon.Information;
        WorkProgressForm.Start(T($"Vérification de « {a.Name} »", $"Checking \"{a.Name}\""),
            T("Chaque fichier est relu et sa signature vérifiée, sans rien modifier. Vous pouvez masquer cette fenêtre : la vérification continue.",
              "Each file is read back and its signature checked, without changing anything. You can hide this window: the check goes on."),
            f =>
        {
            try
            {
                var r = a.Verify(f.Display);
                if (r is null) { text = T("Partage injoignable : vérification impossible.", "Share unreachable: cannot check."); icon = MessageBoxIcon.Warning; }
                else
                {
                    text = T($"{r.Files} fichier(s), {r.Versions} version(s) précédente(s), {r.TrashFiles} fichier(s) en corbeille et " +
                           $"{r.ActivityEntries} événement(s) d'activité vérifiés.\n\n",
                           $"{r.Files} file(s), {r.Versions} previous version(s), {r.TrashFiles} file(s) in the recycle bin and " +
                           $"{r.ActivityEntries} activity event(s) checked.\n\n");
                    if (r.Ok) text += T("Aucun problème : toutes les signatures sont valides.", "No problem: all signatures are valid.");
                    else
                    {
                        icon = MessageBoxIcon.Warning;
                        text += T($"{r.Problems.Count} problème(s) :\n", $"{r.Problems.Count} problem(s):\n") + string.Join("\n", r.Problems.Take(15).Select(p => "• " + p)) +
                                (r.Problems.Count > 15 ? T($"\n… et {r.Problems.Count - 15} autre(s), voir le journal de l'agent.", $"\n… and {r.Problems.Count - 15} more, see the agent log.") : "") +
                                T("\n\nPrévenez un administrateur du dossier.", "\n\nTell an administrator of the folder.");
                    }
                }
            }
            catch (Exception ex) { text = T("Vérification interrompue : ", "Check interrupted: ") + ex.Message; icon = MessageBoxIcon.Warning; }
        }, _ => MessageBox.Show(text, $"Algosafe : {a.Name}", MessageBoxButtons.OK, icon));
    }
}
