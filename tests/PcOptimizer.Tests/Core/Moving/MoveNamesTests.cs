using PcOptimizer.Core.Moving;

namespace PcOptimizer.Tests.Core.Moving;

public class MoveNamesTests
{
    [Theory]
    [InlineData("photo.jpg", false, "photo (2).jpg")]
    [InlineData("archive.tar.gz", false, "archive.tar (2).gz")]
    [InlineData(".profil", false, ".profil (2)")]
    [InlineData("Projet v1.2", true, "Projet v1.2 (2)")]
    public void Nom_numerote(string name, bool directory, string expected) =>
        Assert.Equal(expected, MoveNames.Numbered(name, 2, directory));

    [Fact]
    public void Noms_derives_jamais_trop_longs_ni_coupes_dans_un_caractere()
    {
        var job = Guid.NewGuid();
        // « 😀 » occupe deux unités : une coupe au mauvais endroit donnerait un nom invalide.
        foreach (var name in new[] { new string('a', 255), "a" + string.Concat(Enumerable.Repeat("😀", 127)), string.Concat(Enumerable.Repeat("😀", 127)) })
        {
            foreach (var derived in new[]
            {
                MoveNames.Leaf(MoveNames.Partial(@"D:\" + name, job)),
                MoveNames.Leaf(MoveNames.OriginalAside(@"C:\x\" + name, job)),
                MoveNames.Numbered(name, 12, isDirectory: true),
            })
            {
                Assert.InRange(derived.Length, 1, 255);
                Assert.True(MoveNames.IsSupported(derived), derived);
            }
        }
    }

    [Theory]
    [InlineData("normal.txt", true)]
    [InlineData("☂ été 😀", true)]
    [InlineData("point.", false)]
    [InlineData("espace ", false)]
    [InlineData("NUL", false)]
    [InlineData("com1.txt", false)]
    [InlineData("a/b", false)]
    [InlineData("a:b", false)]
    [InlineData("", false)]
    public void Noms_acceptes(string name, bool expected) => Assert.Equal(expected, MoveNames.IsSupported(name));

    [Fact]
    public void Texte_invalide_refuse()
    {
        Assert.False(MoveNames.IsSupported("a\uD83D"));
        Assert.False(MoveNames.IsSupported("\uDE00a"));
    }

    [Fact]
    public void Parent_et_nom()
    {
        Assert.Equal(@"D:\", MoveNames.Parent(@"D:\a"));
        Assert.Equal(@"D:\a", MoveNames.Parent(@"D:\a\b"));
        Assert.Equal("b", MoveNames.Leaf(@"D:\a\b"));
        Assert.Equal(@"D:\b", MoveNames.Join(@"D:\", "b"));
    }
}
