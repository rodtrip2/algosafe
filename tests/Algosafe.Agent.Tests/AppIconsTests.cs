namespace Algosafe.Agent.Tests;

/// <summary>Icônes intégrées au programme (CI Windows).</summary>
public class AppIconsTests
{
    [Fact]
    public void IconsAreEmbeddedWithEverySize()
    {
        if (!OperatingSystem.IsWindows()) return;
        Assert.NotEqual(SystemIcons.Shield.Handle, AppIcons.Main.Handle);
        Assert.NotEqual(SystemIcons.Warning.Handle, AppIcons.Warning.Handle);
        // Chaque variante de la zone de notification existe dans ses trois états, à 16 et 24 px.
        var names = typeof(AppIcons).Assembly.GetManifestResourceNames();
        foreach (var (variant, _) in AppIcons.Variants)
            foreach (var state in new[] { "" }.Concat(AppIcons.AlertStyles.Select(a => "-" + a.Id)))
            {
                Assert.Contains($"algosafe-zone-{variant}{state}.ico", names);
                foreach (var size in new[] { 16, 24 })
                {
                    using var icon = new Icon(AppIcons.Get(variant, state), size, size);
                    Assert.Equal(size, icon.Width);
                }
            }
        foreach (var size in new[] { 16, 24, 32, 48, 64 })
        {
            using var icon = new Icon(AppIcons.Main, size, size);
            Assert.Equal(size, icon.Width);
        }
        // 256 px (largeur notée 0 dans l'en-tête .ico) : utilisé par l'Explorateur, pas choisi par System.Drawing.
        using var stream = new MemoryStream();
        AppIcons.Main.Save(stream);
        var bytes = stream.ToArray();
        var count = BitConverter.ToUInt16(bytes, 4);
        Assert.Contains(Enumerable.Range(0, count), i => bytes[6 + 16 * i] == 0 && bytes[7 + 16 * i] == 0);
        Assert.Equal(SystemInformation.SmallIconSize.Width, AppIcons.TrayMain.Width);
    }
}
