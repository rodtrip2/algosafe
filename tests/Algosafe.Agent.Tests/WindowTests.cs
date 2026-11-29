using Algosafe.Core.Fleet;
using Algosafe.Core.Keys;
using Algosafe.Core.Signing;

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

            using var form = new FleetForm(fleet, new IdentityStore(Path.Combine(dir, "annuaire")), FleetSurvey.Of(fleet.Fingerprint, []), new AgentConfig());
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
