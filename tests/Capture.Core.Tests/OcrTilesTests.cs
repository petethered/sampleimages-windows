using Capture.Core.Image;

namespace Capture.Core.Tests;

public class OcrTilesTests
{
    [Fact]
    public void SmallImageIsOneTile() =>
        Assert.Equal([new OcrTile(0, 600, 1.0)], OcrTiles.Plan(800, 600, 10000));

    [Fact]
    public void TallImageIsSplitIntoTiles()
    {
        var tiles = OcrTiles.Plan(1200, 30000, 10000);
        Assert.Equal(4, tiles.Count);
        Assert.Equal(0, tiles[0].Top);
        Assert.Equal(30000, tiles[^1].Top + tiles[^1].Height);
        Assert.All(tiles, t => Assert.InRange(t.Height, 1, 10000));
        for (var i = 1; i < tiles.Count; i++)
            Assert.Equal(tiles[i - 1].Top + tiles[i - 1].Height - OcrTiles.Overlap, tiles[i].Top);
    }

    [Fact]
    public void WideImageIsScaledDown()
    {
        var tiles = OcrTiles.Plan(20000, 1000, 10000);
        Assert.Equal([new OcrTile(0, 500, 0.5)], tiles);
    }

    [Fact]
    public void EmptyImageHasNoTiles() => Assert.Empty(OcrTiles.Plan(0, 0, 10000));
}
