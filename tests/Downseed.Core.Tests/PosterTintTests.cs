using Downseed.Core;
using Xunit;

namespace Downseed.Core.Tests;

/// <summary>
/// The colour a card takes from its poster. It is arithmetic over pixels, so it can be pinned: a picture of one colour
/// gives that colour, a coloured picture under a grey wall gives the colour and not the wall, and pixels nobody can see
/// do not vote.
/// </summary>
public class PosterTintTests
{
    private static byte[] Picture(int width, int height, Func<int, int, (byte R, byte G, byte B, byte A)> pixel)
    {
        var buffer = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var (r, g, b, a) = pixel(x, y);
                var i = (y * width + x) * 4;
                buffer[i] = r; buffer[i + 1] = g; buffer[i + 2] = b; buffer[i + 3] = a;
            }
        return buffer;
    }

    [Fact]
    public void APictureOfOneColourIsThatColour()
    {
        var buffer = Picture(32, 32, (_, _) => (18, 90, 140, 255));
        var tint = PosterTint.Average(buffer, 32, 32);
        Assert.Equal(new PosterTint.Tint(18, 90, 140), tint);
        Assert.Equal("#125a8c", tint.ToString());
    }

    [Fact]
    public void AColouredPictureUnderAGreyWallGivesTheColourAndNotTheWall()
    {
        // Nine tenths of the picture is mid grey, one tenth is a saturated red: the average of the pixels is grey, and
        // the tint has to be red, because the wall is not what the film is.
        var buffer = Picture(32, 32, (x, _) => x < 29 ? ((byte)128, (byte)128, (byte)128, (byte)255) : ((byte)220, (byte)30, (byte)30, (byte)255));
        var tint = PosterTint.Average(buffer, 32, 32);
        Assert.True(tint.R > 200, "the red has to lead, got " + tint);
        Assert.True(tint.G < 60, "the grey must not drag the green up, got " + tint);
        Assert.True(tint.B < 60, "the grey must not drag the blue up, got " + tint);
    }

    [Fact]
    public void APictureThatIsReallyGreyComesBackGrey()
    {
        var buffer = Picture(32, 32, (_, y) => ((byte)(y * 8), (byte)(y * 8), (byte)(y * 8), (byte)255));
        var tint = PosterTint.Average(buffer, 32, 32);
        Assert.Equal(tint.R, tint.G);
        Assert.Equal(tint.G, tint.B);
    }

    [Fact]
    public void FullyTransparentPixelsDoNotVote()
    {
        var buffer = Picture(32, 32, (x, _) => x < 16 ? ((byte)255, (byte)0, (byte)0, (byte)0) : ((byte)0, (byte)0, (byte)255, (byte)255));
        var tint = PosterTint.Average(buffer, 32, 32);
        Assert.Equal(new PosterTint.Tint(0, 0, 255), tint);
    }

    [Fact]
    public void ABufferTooShortForItsSizeIsNotReadPast()
    {
        var tint = PosterTint.Average(new byte[16], 32, 32);
        Assert.Equal(new PosterTint.Tint(0, 0, 0), tint);
    }
}
