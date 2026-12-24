using System.IO.Compression;
using System.Text;
using Algosafe.Core.Keys;
using Algosafe.Core.Search;

namespace Algosafe.Tests;

/// <summary>Index de recherche dans le contenu : chiffré sur le disque, mots sans accents, mise à jour par étiquette.</summary>
public sealed class ContentIndexTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "algosafe-index-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly Guid _folder = Guid.NewGuid();
    private readonly InsecureSimulationProtector _claire = new("S-1-5-21-1-1-1-1001");
    private readonly Dictionary<Guid, byte[]> _contents = [];
    private int _opened;

    public ContentIndexTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } }

    private string IndexPath => Path.Combine(_dir, "dossier.idx");

    private ContentIndex.Source Add(string name, byte[] content, string tag = "v1")
    {
        var id = Guid.NewGuid();
        _contents[id] = content;
        return new ContentIndex.Source(id, name, tag, content.Length);
    }

    private Stream Open(Guid id) { _opened++; return new MemoryStream(_contents[id]); }

    private static byte[] Docx(string text)
    {
        var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var w = new StreamWriter(zip.CreateEntry("word/document.xml").Open()))
                w.Write($"<?xml version=\"1.0\"?><w:document xmlns:w=\"x\"><w:body><w:p><w:r><w:t>{text}</w:t></w:r></w:p><w:p><w:r><w:t>Fin</w:t></w:r></w:p></w:body></w:document>");
            using (var w = new StreamWriter(zip.CreateEntry("docProps/core.xml").Open())) w.Write("<a>invisible</a>");
        }
        return buffer.ToArray();
    }

    [Fact]
    public void FindsWordsWithoutCaseOrAccentsByPrefixInTextAndOfficeFiles()
    {
        var index = ContentIndex.Open(IndexPath, _folder, _claire);
        var docx = Add("Réunions/Compte rendu.docx", Docx("Réunion de l'équipe de nuit, décisions"));
        var txt = Add("notes.txt", Encoding.Latin1.GetBytes("Planning des congés d'été"));
        var image = Add("photo.jpg", [1, 2, 3]);
        var r = index.Update([docx, txt, image], Open, long.MaxValue);
        Assert.Equal(3, r.Indexed);
        Assert.Equal(2, _opened); // l'image n'est pas lue

        Assert.Equal("Réunions/Compte rendu.docx", Assert.Single(index.Search("EQUIPE nuit")).Name);
        Assert.Equal("notes.txt", Assert.Single(index.Search("conge ete")).Name); // préfixe, sans accents
        Assert.Single(index.Search("décision")); // « décisions »
        Assert.Empty(index.Search("équipe congés")); // tous les mots dans le même fichier
        Assert.Empty(index.Search("invisible")); // seules les parties qui portent le texte
        Assert.Empty(index.Search("findocument")); // un espace entre deux éléments
        Assert.Single(index.Search("fin"));
    }

    [Fact]
    public void IsEncryptedOnDiskAndOnlyOpensForItsOwner()
    {
        var index = ContentIndex.Open(IndexPath, _folder, _claire);
        index.Update([Add("secret.txt", "motconfidentiel vaccination"u8.ToArray())], Open, long.MaxValue);
        index.Save(IndexPath);
        var raw = File.ReadAllBytes(IndexPath);
        Assert.DoesNotContain("motconfidentiel", Encoding.Latin1.GetString(raw));
        Assert.DoesNotContain("secret.txt", Encoding.Latin1.GetString(raw));

        Assert.Single(ContentIndex.Open(IndexPath, _folder, _claire).Search("motconfidentiel"));
        // Autre compte, ou index d'un autre dossier : index vide (reconstruit), jamais une erreur.
        Assert.Equal(0, ContentIndex.Open(IndexPath, _folder, new InsecureSimulationProtector("S-1-5-21-1-1-1-1002")).Count);
        Assert.Equal(0, ContentIndex.Open(IndexPath, Guid.NewGuid(), _claire).Count);
        raw[^5] ^= 1;
        File.WriteAllBytes(IndexPath, raw);
        Assert.Equal(0, ContentIndex.Open(IndexPath, _folder, _claire).Count); // altéré

        Assert.True(ContentIndex.Delete(IndexPath));
        Assert.False(File.Exists(IndexPath));
    }

    [Fact]
    public void RereadsOnlyChangedFilesAndFollowsRenamesAndDeletions()
    {
        var index = ContentIndex.Open(IndexPath, _folder, _claire);
        var a = Add("a.txt", "pomme"u8.ToArray());
        var b = Add("b.txt", "poire"u8.ToArray());
        index.Update([a, b], Open, long.MaxValue);
        _opened = 0;

        _contents[a.FileId] = "cerise"u8.ToArray();
        var r = index.Update([a with { Tag = "v2", Name = "dossier/a.txt" }, b with { Name = "c.txt" }], Open, long.MaxValue);
        Assert.Equal(1, _opened); // seul a.txt a changé
        Assert.Equal(1, r.Renamed);
        Assert.Equal("dossier/a.txt", Assert.Single(index.Search("cerise")).Name);
        Assert.Empty(index.Search("pomme"));
        Assert.Equal("c.txt", Assert.Single(index.Search("poire")).Name);

        r = index.Update([b with { Name = "c.txt" }], Open, long.MaxValue);
        Assert.Equal(1, r.Removed);
        Assert.Empty(index.Search("cerise"));
    }

    [Fact]
    public void ReadsAtMostTheBudgetPerPassAndRetriesUnreachableFiles()
    {
        var index = ContentIndex.Open(IndexPath, _folder, _claire);
        var files = Enumerable.Range(0, 5).Select(i => Add($"f{i}.txt", Encoding.UTF8.GetBytes($"mot{i} " + new string('x', 100)))).ToList();
        var r = index.Update(files, Open, 250);
        Assert.True(r.Remaining > 0);
        Assert.True(r.Indexed is >= 2 and < 5);
        while (r.Remaining > 0) r = index.Update(files, Open, 250);
        Assert.Single(index.Search("mot4"));

        var down = Add("absent.txt", "plusloin"u8.ToArray());
        r = index.Update([.. files, down], _ => throw new IOException("partage injoignable"), long.MaxValue);
        Assert.Equal(1, r.Remaining); // repris au passage suivant
        index.Update([.. files, down], Open, long.MaxValue);
        Assert.Single(index.Search("plusloin"));
    }

    [Fact]
    public void WordsSplitByFormattingAreFound()
    {
        var index = ContentIndex.Open(IndexPath, _folder, _claire);
        var docx = Add("a.docx", Docx("Bon</w:t></w:r><w:r><w:rPr><w:b/></w:rPr><w:t>jour</w:t></w:r><w:r><w:tab/><w:t>suite"));
        index.Update([docx], Open, long.MaxValue);
        Assert.Single(index.Search("bonjour suite"));
        Assert.Empty(index.Search("jour"));
        Assert.Empty(index.Search("suitefin"));
    }

    [Fact]
    public void InvalidUnicodeDoesNotStopTheIndex()
    {
        var index = ContentIndex.Open(IndexPath, _folder, _claire);
        var bad = Add("a.txt", [0xFF, 0xFE, 0x41, 0x00, 0x00, 0xD8, 0x42, 0x00, 0xFE, 0xFF]);
        var alsoBad = Add("b.txt", Encoding.UTF8.GetBytes("abc \uFFFE def"));
        var r = index.Update([bad, alsoBad, Add("c.txt", "normal"u8.ToArray())], Open, long.MaxValue);
        Assert.Equal(0, r.Remaining);
        Assert.Single(index.Search("normal"));
    }

    [Fact]
    public void LongUtf8TextCutInTheMiddleOfACharacterKeepsItsAccents()
    {
        var text = "xété " + new string('é', 3 << 20); // caractère de 2 octets coupé à 4 Mio
        Assert.Contains("ete", TextExtractor.Extract("a.txt", new MemoryStream(Encoding.UTF8.GetBytes(text)))!.Normalize(NormalizationForm.FormD).Replace("\u0301", ""));
        Assert.DoesNotContain("Ã", TextExtractor.Extract("a.txt", new MemoryStream(Encoding.UTF8.GetBytes(text))));
    }

    [Fact]
    public void BigFilesThatAreNotReadCostNothing()
    {
        var index = ContentIndex.Open(IndexPath, _folder, _claire);
        var down = Add("absent.txt", "x"u8.ToArray());
        var video = new ContentIndex.Source(Guid.NewGuid(), "film.mp4", "v1", 5L << 30);
        var r = index.Update([down, video], _ => throw new IOException("injoignable"), 1000);
        Assert.Equal((1, 1), (r.Indexed, r.Remaining));
    }
}
