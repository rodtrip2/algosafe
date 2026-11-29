using Algosafe.Core.Sync;

namespace Algosafe.Tests;

public class NameTests
{
    [Theory]
    [InlineData("C:x.txt")]
    [InlineData("a.txt:cache")]
    [InlineData("NUL")]
    [InlineData("com1.txt")]
    [InlineData("LPT9")]
    [InlineData("nom.")]
    [InlineData("nom ")]
    [InlineData("a?b")]
    [InlineData("a\tb")]
    [InlineData("..")]
    [InlineData("a\\b")]
    public void NamesWindowsCannotCreateAreRefused(string leaf) =>
        Assert.Throws<ArgumentException>(() => FolderPaths.CheckLeaf(leaf));

    [Theory]
    [InlineData("Compte rendu (conflit Claire 2026-11-28 01h00).docx")]
    [InlineData("console.txt")]
    [InlineData("COM10.txt")]
    [InlineData(".gitignore")]
    [InlineData("Été 2026 – planning.xlsx")]
    public void OrdinaryNamesAreAccepted(string leaf) => FolderPaths.CheckLeaf(leaf);
}
