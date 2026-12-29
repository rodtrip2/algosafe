using Algosafe.Core.Fleet;
using Algosafe.Core.Keys;
using Algosafe.Core.Notifications;
using Algosafe.Core.Signing;
using Algosafe.Core.Sync;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent.Tests;

/// <summary>
/// Fenêtres à navigation (CI Windows) : elles tiennent dans l'écran et chaque section s'affiche. Si ALGOSAFE_CAPTURES est
/// défini, une capture de chaque section y est enregistrée (artefact « captures-fenetres » de la CI).
/// </summary>
public class WindowTests
{
    [Fact]
    public void FleetWindowFitsTheScreenAndShowsEverySection()
    {
        if (!OperatingSystem.IsWindows()) return;
        RunSta(() =>
        {
            var dir = Path.Combine(Path.GetTempPath(), "algosafe-fenetres-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(Path.Combine(dir, "annuaire"));
            using var key = SigningKey.Generate();
            const string sid = "S-1-5-21-7-7-7-700";
            var fleet = FleetDirectory.Create(Path.Combine(dir, FleetDirectory.DefaultName), FleetRules.Create(key, sid, "Installateur"), new PinStore(Path.Combine(dir, "epingles")));
            fleet.Append(FleetRules.SetSettings(fleet.Current, new FleetSettings(MaxOfflineDays: 14, AutoUpdate: true), key, sid));
            fleet.Append(FleetRules.SetException(fleet.Current, "Équipe de nuit", ["S-1-5-21-7-7-7-801", "K-0123"], new FleetSettings(MaxOfflineDays: 30, Paranoid: true), key, sid));
            fleet.Append(FleetRules.SetPerson(fleet.Current, "S-1-5-21-7-7-7-801", "Alice", new FleetSettings(MaxOfflineDays: 7), key, sid));

            using var form = new FleetForm(fleet, new IdentityStore(Path.Combine(dir, "annuaire")), FleetSurvey.Of(fleet.Fingerprint, []), new AgentConfig(),
                _ => throw new InvalidOperationException("pas de signature dans cet essai"));
            form.StartPosition = FormStartPosition.Manual;
            form.Location = new Point(0, 0);
            form.ShowInTaskbar = false;
            form.Show();
            Application.DoEvents();
            var area = Screen.FromControl(form).WorkingArea;
            Assert.True(form.Width <= area.Width && form.Height <= area.Height, $"{form.Size} > {area.Size}");
            Assert.Equal(7, form.SectionCount); // Général, Réglages, Membres (0.17.0), Groupes, Installateurs, Identités (0.44.0), Postes et parcs
            for (int i = 0; i < form.SectionCount; i++)
            {
                form.ShowSectionAt(i);
                Application.DoEvents();
                Capture(form, $"parc-{i + 1}");
            }
            // Petit écran : la taille minimale reste utilisable (le contenu défile).
            form.Size = form.MinimumSize;
            form.ShowSectionAt(1);
            Application.DoEvents();
            Capture(form, "parc-petit-ecran");
            form.Close();
        });
    }

    [Fact]
    public void ShareWindowHeaderWrapsInsteadOfBeingCut()
    {
        if (!OperatingSystem.IsWindows()) return;
        RunSta(() =>
        {
            var dir = Path.Combine(Path.GetTempPath(), "algosafe-partager-" + Guid.NewGuid().ToString("N")[..8]);
            var owner = new InsecureSimulationProtector("S-1-5-21-7-7-7-900");
            var store = new IdentityStore(Path.Combine(dir, "annuaire"));
            store.Create(owner);
            store.Create(new InsecureSimulationProtector("S-1-5-21-7-7-7-901"));
            using var ownerKey = store.OpenOwn(owner);
            using var rsa = System.Security.Cryptography.RSA.Create(2048);
            var recovery = new Algosafe.Core.Recovery.RecoveryPublicKey("Code personnel de quelqu'un dont le nom est assez long pour passer à la ligne", rsa.ExportSubjectPublicKeyInfo());
            var (genesis, ring) = FolderKeys.Create(owner, ownerKey, [recovery], "Essai");
            ring.Dispose();
            FolderJournal.Create(Path.Combine(dir, "dossier"), genesis);
            var access = new FolderAccess(() => FolderJournal.Load(Path.Combine(dir, "dossier")), owner, store);

            using var form = new ShareForm("Essai", access, owner.CurrentUserSid, () => { });
            form.StartPosition = FormStartPosition.Manual;
            form.Location = new Point(0, 0);
            form.ShowInTaskbar = false;
            form.Show();
            Application.DoEvents();
            var area = Screen.FromControl(form).WorkingArea;
            Assert.True(form.Width <= area.Width && form.Height <= area.Height, $"{form.Size} > {area.Size}");
            var header = form.Controls.OfType<Label>().Single();
            void HeaderFits()
            {
                var need = TextRenderer.MeasureText(header.Text, header.Font, new Size(header.Width - header.Padding.Horizontal, int.MaxValue), TextFormatFlags.WordBreak).Height;
                Assert.True(header.Height >= need + header.Padding.Vertical, $"en-tête {header.Height} < {need + header.Padding.Vertical}");
            }
            HeaderFits();
            Capture(form, "partager");
            form.Size = form.MinimumSize;
            Application.DoEvents();
            HeaderFits();
            Capture(form, "partager-petit-ecran");

            using var add = new AddMemberDialog(access, new VerifiedPeople(new PinStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))))) { StartPosition = FormStartPosition.Manual, Location = new Point(0, 0), ShowInTaskbar = false };
            add.Show();
            for (int i = 0; i < 20; i++) { Application.DoEvents(); Thread.Sleep(25); } // annuaire lu en arrière-plan
            Capture(add, "ajouter-personne");
            add.Close();
            form.Close();
        });
    }

    [Fact]
    public void ServicesWindowShowsRolesAndFitsTheScreen()
    {
        if (!OperatingSystem.IsWindows()) return;
        RunSta(() =>
        {
            var dir = Path.Combine(Path.GetTempPath(), "algosafe-services-" + Guid.NewGuid().ToString("N")[..8]);
            var pole = new InsecureSimulationProtector("S-1-5-21-7-7-7-910");
            var cadre = new InsecureSimulationProtector("S-1-5-21-7-7-7-911");
            var store = new IdentityStore(Path.Combine(dir, "annuaire"));
            store.Create(pole);
            var cadreRecord = store.Create(cadre);
            using var poleKey = store.OpenOwn(pole);
            using var rsa = System.Security.Cryptography.RSA.Create(2048);
            var rk = new Algosafe.Core.Recovery.RecoveryPublicKey("Responsable des services", rsa.ExportSubjectPublicKeyInfo());
            var path = Path.Combine(dir, Algosafe.Core.Services.ServiceDirectory.DefaultName);
            var services = Algosafe.Core.Services.ServiceDirectory.Create(path, Algosafe.Core.Services.ServiceRules.Create(poleKey, pole.CurrentUserSid, rk, null));
            services.Append(Algosafe.Core.Services.ServiceRules.Sign(Algosafe.Core.Services.ServiceRules.AddService(services.Current, "Cardiologie", cadre.CurrentUserSid, cadreRecord.PublicKey, rk with { Label = "Responsable cardiologie" }), pole.CurrentUserSid, poleKey));
            services.Append(Algosafe.Core.Services.ServiceRules.Sign(Algosafe.Core.Services.ServiceRules.AddPole(services.Current, "Médecine", cadre.CurrentUserSid, cadreRecord.PublicKey, rk with { Label = "Responsable pôle médecine" }), pole.CurrentUserSid, poleKey));
            services.Append(Algosafe.Core.Services.ServiceRules.Sign(Algosafe.Core.Services.ServiceRules.SetServicePole(services.Current, "Cardiologie", "Médecine"), pole.CurrentUserSid, poleKey));

            using var form = new ServicesForm(path, store, pole.CurrentUserSid);
            form.StartPosition = FormStartPosition.Manual;
            form.Location = new Point(0, 0);
            form.ShowInTaskbar = false;
            form.Show();
            Application.DoEvents();
            var area = Screen.FromControl(form).WorkingArea;
            Assert.True(form.Width <= area.Width && form.Height <= area.Height, $"{form.Size} > {area.Size}");
            Assert.Equal(4, form.SectionCount); // Général, Organisation, Pôles, Services
            for (int i = 0; i < form.SectionCount; i++)
            {
                form.ShowSectionAt(i);
                Application.DoEvents();
                Capture(form, $"services-{i + 1}");
            }
            form.Close();

            // Sans liste : une seule section, pour la créer.
            using var empty = new ServicesForm(Path.Combine(dir, "aucune"), store, cadre.CurrentUserSid) { ShowInTaskbar = false };
            empty.Show();
            Application.DoEvents();
            Assert.Equal(1, empty.SectionCount);
            Capture(empty, "services-aucune-liste");
            empty.Close();
        });
    }

    [Fact]
    public void KeysWindowListsKeysAndFitsTheScreen()
    {
        if (!OperatingSystem.IsWindows()) return;
        RunSta(() =>
        {
            var key = new Algosafe.Core.Keys.OwnedKey(Algosafe.Core.Keys.OwnedKeyKind.Recovery, "Clé de récupération « Essai »", "0123456789ABCDEF", "code papier",
                ["responsable des services"], [new Algosafe.Core.Keys.KeyFile("Essai.pub.json", null, [1])], "fichier .prive.json introuvable");
            using var form = new KeysForm(_ => [key], null) { StartPosition = FormStartPosition.Manual, Location = new Point(0, 0), ShowInTaskbar = false };
            form.Show();
            Application.DoEvents();
            var area = Screen.FromControl(form).WorkingArea;
            Assert.True(form.Width <= area.Width && form.Height <= area.Height, $"{form.Size} > {area.Size}");
            Assert.Equal(1, form.SectionCount);
            Capture(form, "mes-cles");
            form.Close();
        });
    }

    [Fact]
    public void SettingsWindowShowsItsFiveSectionsAndFitsTheScreen()
    {
        if (!OperatingSystem.IsWindows()) return;
        RunSta(() =>
        {
            var disk = Path.Combine(Path.GetTempPath(), "algosafe-reglages-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(disk);
            using var form = new SettingsForm(new AgentConfig { Backup = disk }, new SettingsActions(), "backup");
            form.StartPosition = FormStartPosition.Manual;
            form.Location = new Point(0, 0);
            form.ShowInTaskbar = false;
            form.Show();
            Application.DoEvents();
            var area = Screen.FromControl(form).WorkingArea;
            Assert.True(form.Width <= area.Width && form.Height <= area.Height, $"{form.Size} > {area.Size}");
            Assert.Equal(5, form.SectionCount);
            for (int i = 0; i < form.SectionCount; i++)
            {
                form.ShowSectionAt(i);
                Application.DoEvents();
                Capture(form, $"reglages-{i + 1}");
            }
            form.Size = form.MinimumSize;
            form.ShowSectionAt(2);
            Application.DoEvents();
            Capture(form, "reglages-petit-ecran");
            form.Close();
        });
    }

    [Fact]
    public void RestoreWindowListsTheFoldersFoundOnTheBackupDisk()
    {
        if (!OperatingSystem.IsWindows()) return;
        RunSta(() =>
        {
            var dir = Path.Combine(Path.GetTempPath(), "algosafe-restaurer-" + Guid.NewGuid().ToString("N")[..8]);
            var owner = new InsecureSimulationProtector("S-1-5-21-7-7-7-920");
            var store = new IdentityStore(Path.Combine(dir, "annuaire"));
            store.Create(owner);
            using var ownerKey = store.OpenOwn(owner);
            using var rsa = System.Security.Cryptography.RSA.Create(2048);
            var (genesis, ring) = FolderKeys.Create(owner, ownerKey, [new Algosafe.Core.Recovery.RecoveryPublicKey("Responsable", rsa.ExportSubjectPublicKeyInfo())], "Essai");
            ring.Dispose();
            var folder = Path.Combine(dir, "dossier");
            var journal = FolderJournal.Create(folder, genesis);
            var disk = Path.Combine(dir, "disque");
            Algosafe.Core.Backup.BackupStore.Backup(disk, folder, journal, owner, null);
            var config = new AgentConfig { Backup = disk };
            config.Folders.Add(new FolderLink(folder, "Cardiologie") { FolderId = journal.Current.FolderId });

            using var dlg = new RestoreBackupDialog(config, () => owner) { StartPosition = FormStartPosition.Manual, Location = new Point(0, 0), ShowInTaskbar = false };
            dlg.Show();
            Application.DoEvents();
            var list = FindAll<ListView>(dlg).Single();
            Assert.Single(list.Items.Cast<ListViewItem>());
            Assert.Equal("Cardiologie", list.Items[0].Text);
            Capture(dlg, "restaurer");
            dlg.Close();

            using var open = new RecoveryOpenDialog(config, dir) { StartPosition = FormStartPosition.Manual, Location = new Point(0, 0), ShowInTaskbar = false };
            open.Show();
            Application.DoEvents();
            Capture(open, "recuperer-fichiers");
            open.Close();
        });
    }

    [Fact]
    public void MissingRightsOfferToFixSkipOrCancel()
    {
        if (!OperatingSystem.IsWindows()) return;
        RunSta(() =>
        {
            static AccessIssue Issue(string name, bool mine, AccessItemKind kind = AccessItemKind.File) => new(new AccessItem(@"\\serveur\partage\Cardiologie\" + name, name, kind), mine);
            void Check(string capture, bool fix, bool skip, params AccessIssue[] issues)
            {
                using var dlg = new WriteAccessDialog("Cardiologie", issues) { StartPosition = FormStartPosition.Manual, Location = new Point(0, 0), ShowInTaskbar = false };
                dlg.Show();
                Application.DoEvents();
                var buttons = FindAll<Button>(dlg).ToList();
                Assert.Equal([fix, skip, true], buttons.Select(b => b.Enabled).ToArray());
                Assert.Null(dlg.AcceptButton); // Entrée ne change aucun droit
                Assert.Equal(issues.Length, FindAll<ListView>(dlg).Single().Items.Count);
                Capture(dlg, capture);
                buttons.Last(b => b.Enabled && b != buttons[2]).PerformClick();
                Assert.Equal(skip ? WriteAccessChoice.Skip : WriteAccessChoice.Fix, dlg.Choice);
            }
            Check("droits-insuffisants", true, true, Issue("Planning/gardes janvier.xlsx", true), Issue("protocole.docx", false), Issue("Archives", true, AccessItemKind.Directory));
            Check("droits-dossier", true, false, Issue("", true, AccessItemKind.Root));
        });
    }

    [Fact]
    public void OpenFilesOfferToCloseRetrySkipOrCancel()
    {
        if (!OperatingSystem.IsWindows()) return;
        RunSta(() =>
        {
            static OpenDocument Doc(string name, string? program, string? owner, params nint[] windows) =>
                new(new AccessItem(@"\\serveur\partage\Cardiologie\" + name, name, AccessItemKind.File), program, windows, owner);
            void Check(string capture, int closable, int click, OpenFilesChoice expected, params OpenDocument[] files)
            {
                var asked = new List<OpenDocument>();
                using var dlg = new OpenFilesDialog("Cardiologie", files, asked.AddRange) { StartPosition = FormStartPosition.Manual, Location = new Point(0, 0), ShowInTaskbar = false };
                dlg.Show();
                Application.DoEvents();
                var buttons = FindAll<Button>(dlg).ToList();
                Assert.Equal([closable > 0, true, true, true], buttons.Select(b => b.Enabled).ToArray());
                Assert.Null(dlg.AcceptButton);
                if (closable > 0)
                {
                    buttons[0].PerformClick(); // la fenêtre reste, en attendant « Réessayer »
                    Assert.True(dlg.Visible);
                    Assert.False(buttons[0].Enabled);
                }
                Assert.Equal(closable, asked.Count);
                Capture(dlg, capture);
                buttons[click].PerformClick();
                Assert.Equal(expected, dlg.Choice);
            }
            Check("fichiers-ouverts", 1, 1, OpenFilesChoice.Retry, Doc("Planning/gardes janvier.xlsx", "Microsoft Excel", null, 42), Doc("protocole.docx", null, "Zoé Martin"), Doc("notes.txt", null, null));
            Check("fichiers-ouverts-ailleurs", 0, 2, OpenFilesChoice.Skip, Doc("protocole.docx", null, "Zoé Martin"));
            Check("fichiers-ouverts-annuler", 0, 3, OpenFilesChoice.Cancel, Doc("protocole.docx", null, null));
        });
    }

    [Fact]
    public void RemovingEncryptionAsksForAnExplicitConfirmation()
    {
        if (!OperatingSystem.IsWindows()) return;
        RunSta(() =>
        {
            var survey = new Algosafe.Core.Sync.FolderDecryption.Survey(12, 3_400_000, 2, 5, 1, 3, false, []);
            using var dlg = new RemoveEncryptionDialog("Cardiologie", @"\\serveur\partage\Cardiologie", survey, "3,2 Mo")
                { StartPosition = FormStartPosition.Manual, Location = new Point(0, 0), ShowInTaskbar = false };
            dlg.Show();
            Application.DoEvents();
            var go = FindAll<Button>(dlg).Single(b => b.DialogResult == DialogResult.OK);
            Assert.False(go.Enabled); // rien sans la case cochée
            Assert.Null(dlg.AcceptButton); // Entrée ne lance rien
            FindAll<CheckBox>(dlg).Single().Checked = true;
            Assert.True(go.Enabled);
            Capture(dlg, "retirer-chiffrement");
            dlg.Close();
        });
    }

    [Fact]
    public void ThePersonalCodeCanBeCopiedOutsideTheClipboardHistory()
    {
        if (!OperatingSystem.IsWindows()) return;
        RunSta(() =>
        {
            using var dlg = new PersonalCodeDialog("ABCD-EFGH-IJKL-MNOP") { StartPosition = FormStartPosition.Manual, Location = new Point(0, 0), ShowInTaskbar = false };
            dlg.Show();
            Application.DoEvents();
            var copy = FindAll<Button>(dlg).Single(b => b.Text == Algosafe.Core.Text.Lang.T("Copier le code", "Copy the code"));
            Capture(dlg, "code-personnel");
            copy.PerformClick();
            Application.DoEvents();
            // Session de CI sans presse-papiers utilisable : la fenêtre le dit, rien d'autre à vérifier.
            if (FindAll<Label>(dlg).Any(l => l.Text == SecureClipboard.FailedText)) { dlg.Close(); return; }
            Assert.Equal("ABCD-EFGH-IJKL-MNOP", Clipboard.GetText());
            Assert.True(Clipboard.GetDataObject()!.GetDataPresent("CanIncludeInClipboardHistory"));
            SecureClipboard.ClearNow();
            Assert.False(Clipboard.ContainsText());
            // Un texte copié ensuite par l'utilisateur n'est pas effacé.
            SecureClipboard.Copy("secret");
            Clipboard.SetText("autre chose");
            SecureClipboard.ClearNow();
            Assert.Equal("autre chose", Clipboard.GetText());
            Clipboard.Clear();
            dlg.Close();
        });
    }

    private static IEnumerable<T> FindAll<T>(Control root) where T : Control =>
        root.Controls.Cast<Control>().SelectMany(c => (c is T t ? new[] { t } : Array.Empty<T>()).Concat(FindAll<T>(c)));

    [Fact]
    public void ProgressWindowShowsBytesTimeLeftAndAStallNotice()
    {
        if (!OperatingSystem.IsWindows()) return;
        RunSta(() =>
        {
            using var form = new WorkProgressForm("Chiffrement de « Compta »", "Chaque fichier est chiffré, relu pour vérification, puis son original en clair est effacé du partage.", canStop: true);
            form.StartPosition = FormStartPosition.Manual;
            form.Location = new Point(0, 0);
            form.ShowInTaskbar = false;
            form.Show();
            Application.DoEvents();
            Assert.Equal(ProgressBarStyle.Marquee, form.Display.Bar.Style); // rien reçu : la barre défile, elle ne reste pas figée
            Capture(form, "progression-debut");

            var big = new Algosafe.Core.Text.WorkProgress(450, 1000, 11, 340, @"Comptes rendus\2026\réunion.mp4", 300L << 20, 1L << 30);
            form.Display.Report(big);
            form.Display.Refresh();
            Assert.Equal(ProgressBarStyle.Continuous, form.Display.Bar.Style);
            Assert.Equal(450, form.Display.Bar.Value);
            Assert.StartsWith("45 % · ", form.Display.Summary.Text);
            Assert.Contains("340", form.Display.Summary.Text);
            Assert.StartsWith(Algosafe.Core.Text.ProgressText.Item(big), form.Display.Item.Text); // « réunion.mp4 (29 % de 1,00 Go) »
            Assert.Contains("29 %", form.Display.Item.Text);
            Capture(form, "progression-gros-fichier");

            // La hauteur ne change pas d'un fichier à l'autre, même avec un chemin très long.
            var height = form.Height;
            form.Display.Report(new Algosafe.Core.Text.WorkProgress(460, 1000, 12, 340, string.Join("\\", Enumerable.Repeat("un dossier au nom très long", 12)) + "\\x.docx", 10, 100));
            form.Display.Refresh();
            Application.DoEvents();
            Assert.Equal(height, form.Height);

            form.Display.Step("Copie du programme sur ce PC…");
            form.Display.Refresh();
            Assert.True(form.Display.Heading.Visible);
            Assert.Equal(ProgressBarStyle.Marquee, form.Display.Bar.Style);
            form.Close();
        });
    }

    [Fact]
    public void AQuickTaskShowsItsWindowOnlyIfItLasts()
    {
        if (!OperatingSystem.IsWindows()) return;
        RunSta(() =>
        {
            Assert.Equal(0, WorkProgressForm.Run(null, "Essai", null, f => f.Opacity, quick: true));
            var later = WorkProgressForm.Run(null, "Essai", null, f =>
            {
                for (int i = 0; i < 100 && f.Opacity < 1; i++) Thread.Sleep(100);
                return f.Opacity;
            }, quick: true);
            Assert.Equal(1, later);
            Assert.Throws<IOException>(() => WorkProgressForm.Wait(null, "Essai", () => throw new IOException("partage injoignable")));
        });
    }

    [Fact]
    public void WorkRunsOffTheInterfaceThreadAndItsErrorIsRethrown()
    {
        if (!OperatingSystem.IsWindows()) return;
        RunSta(() =>
        {
            int ui = Environment.CurrentManagedThreadId;
            var worker = WorkProgressForm.Run(null, "Essai", null, f =>
            {
                f.Display.Report(new Algosafe.Core.Text.WorkProgress(1, 2));
                return Environment.CurrentManagedThreadId;
            });
            Assert.NotEqual(ui, worker);
            var ex = Assert.Throws<IOException>(() => WorkProgressForm.Run<int>(null, "Essai", null, _ => throw new IOException("disque plein")));
            Assert.Equal("disque plein", ex.Message);
        });
    }

    [Fact]
    public void TrayPanelListsFoldersAndNoticesAndOpensTheClickedOne()
    {
        if (!OperatingSystem.IsWindows()) return;
        RunSta(() =>
        {
            Notice? opened = null;
            var center = new NoticeCenter();
            var activity = new SyncActivity(Running: true, Total: 40, Done: 12, Name: "Comptes rendus\\réunion.docx", Transfer: SyncTransfer.Sending, ItemDone: 6 << 20, ItemSize: 10 << 20, Files: 1240);
            var folders = new List<PanelFolder>
            {
                new("Cardiologie", FolderAgent.UpToDate, false, activity, () => { }),
                new("Équipe R&D", "partage injoignable", true, new SyncActivity(Files: 25, Waiting: 2), () => { }),
            };
            for (int i = 0; i < 12; i++)
                center.Add($"Fichier en clair sur le partage {i}", "Cardiologie : budget.xlsx, planning.docx et 3 autre(s). Menu Algosafe > dossier > « Fichiers en clair » pour les chiffrer.", i % 2 == 0, () => { });
            TrayPanel Open() => new(() => folders, center, n => opened = n, [("Tableau de bord", () => { }), ("Synchroniser maintenant", () => { }), ("Réglages…", () => { })],
                new Point(Screen.PrimaryScreen!.WorkingArea.Right - 100, Screen.PrimaryScreen.WorkingArea.Bottom)) { StayOpen = true };

            using (var panel = Open())
            {
                panel.Show();
                Application.DoEvents();
                Assert.True(Screen.FromControl(panel).WorkingArea.Contains(panel.Bounds), panel.Bounds.ToString());
                Assert.False(center.Pending); // liste sous les yeux : pas de bulle en plus
                var texts = All(panel).Select(c => c.Text).ToList();
                Assert.Contains(T("Synchronisation : 12 fichier(s) sur 40", "Syncing: 12 of 40 file(s)"), texts);
                Assert.Contains(T("12 fichier(s) sur 40, 28 restant(s)", "12 of 40 file(s), 28 left"), texts);
                Assert.Contains(texts, t => t.StartsWith(T("Envoi : ", "Sending: ")) && t.Contains("60 %"));
                Assert.Contains(T("23 synchronisé(s), 2 à synchroniser", "23 synced, 2 to sync") + " · partage injoignable", texts);
                Capture(panel, "panneau-synchronisation");

                // Synchronisation terminée : les textes suivent sans reconstruire la liste.
                folders[0] = folders[0] with { Activity = new SyncActivity(Files: 1240) };
                panel.RefreshContent();
                Assert.Contains(T("1 dossier(s) avec un problème", "1 folder(s) with a problem"), All(panel).Select(c => c.Text));

                // Croix d'une notification, puis clic sur une autre : elle s'ouvre et le panneau se ferme.
                var first = center.All[0];
                All(panel).OfType<Button>().First(b => b.AccessibleName == T("Effacer : ", "Dismiss: ") + first.Title).PerformClick();
                panel.RefreshContent();
                Assert.DoesNotContain(first, center.All);
                var wanted = center.All[0];
                var title = All(panel).OfType<Label>().First(l => l.Text == wanted.Title);
                typeof(Control).GetMethod("OnClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(title, [EventArgs.Empty]);
                Assert.Same(wanted, opened);
                Assert.True(panel.IsDisposed);
            }

            center.Clear();
            folders.RemoveAt(1);
            using var calm = Open();
            calm.Show();
            Application.DoEvents();
            Assert.Contains(T("Tout est synchronisé", "Everything is synced"), All(calm).Select(c => c.Text));
            Assert.Contains(T("Aucune notification.", "No notifications."), All(calm).Select(c => c.Text));
            Capture(calm, "panneau-vide");
            calm.Close();
        });
    }

    private static IEnumerable<Control> All(Control parent) => parent.Controls.Cast<Control>().SelectMany(c => All(c).Prepend(c));

    [Fact]
    public void ServerNameWindowExplainsAndLeavesTheChoice()
    {
        if (!OperatingSystem.IsWindows()) return;
        RunSta(() =>
        {
            const string ip = @"\\192.0.2.10\Partage\", name = @"\\SRV-FICHIERS\Partage\";
            var plan = new ServerNamePlan(new Dictionary<string, string> { ["192.0.2.10"] = "SRV-FICHIERS" },
                [new(ip + "Planning", name + "Planning"), new(ip + "Budget", name + "Budget")], [new(ip + "Commun", name + "Commun")], [], [@"\\192.0.2.99\Ancien"]);
            using var form = new ServerNameDialog(plan, automatic: true) { StartPosition = FormStartPosition.Manual, Location = new Point(0, 0), ShowInTaskbar = false };
            form.Show();
            Application.DoEvents();
            Assert.True(form.ReplaceFolders);
            Assert.False(form.ReplacePins); // à cocher par la personne
            var area = Screen.FromControl(form).WorkingArea;
            Assert.True(form.Width <= area.Width && form.Height <= area.Height, $"{form.Size} > {area.Size}");
            Capture(form, "nom-du-serveur");
        });
    }

    private static void Capture(Form form, string name)
    {
        var target = Environment.GetEnvironmentVariable("ALGOSAFE_CAPTURES");
        if (string.IsNullOrEmpty(target)) return;
        Directory.CreateDirectory(target);
        using var bmp = new Bitmap(form.Width, form.Height);
        form.DrawToBitmap(bmp, new Rectangle(Point.Empty, form.Size));
        bmp.Save(Path.Combine(target, name + ".png"), System.Drawing.Imaging.ImageFormat.Png);
    }

    private static void RunSta(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() => { try { action(); } catch (Exception ex) { error = ex; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null) throw new Xunit.Sdk.XunitException(error.ToString());
    }
}
