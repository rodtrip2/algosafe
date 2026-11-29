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
        foreach (var size in new[] { 16, 24, 32, 48, 256 })
        {
            using var icon = new Icon(AppIcons.Main, size, size);
            Assert.Equal(size, icon.Width);
        }
        Assert.Equal(SystemInformation.SmallIconSize.Width, AppIcons.TrayMain.Width);
    }
}
