using Sgm.Core.Text;

namespace Sgm.Core.Tests;

public class TitleNormalizerTests
{
    [Theory]
    [InlineData("Tom Clancy’s Rainbow Six® Siege", "tom clancys rainbow six siege")]
    [InlineData("Pokémon: Ranger & Friends", "pokemon ranger and friends")]
    [InlineData("原神", "原神")]
    public void NormalizesTitles(string title, string expected)
        => Assert.Equal(expected, TitleNormalizer.Normalize(title));

    [Fact]
    public void ExactTitleWinsOverEdition()
        => Assert.Equal(1, TitleNormalizer.FindMatch("Hades", new[] { "Hades Deluxe Edition", "Hades" }));

    [Fact]
    public void EditionWordingStillMatches()
        => Assert.Equal(0, TitleNormalizer.FindMatch("Minecraft for Windows", new[] { "Minecraft" }));

    [Theory]
    [InlineData("Hades", "Hades II")]
    [InlineData("FIFA 22", "FIFA 23")]
    [InlineData("原神", "崩坏")]
    public void DifferentGamesDontMatch(string title, string candidate)
        => Assert.Equal(-1, TitleNormalizer.FindMatch(title, new[] { candidate }));
}
