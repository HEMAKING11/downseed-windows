using Downseed.Core;
using Xunit;

namespace Downseed.Core.Tests;

/// <summary>
/// The guard that decides whether a width has to be set. Its whole reason to exist is the unset case: NaN compares
/// false against everything, so a plain "is it different" check answers "no" for a width that was never applied.
/// </summary>
public class SizingTests
{
    [Fact]
    public void An_unset_width_is_set() => Assert.True(Sizing.NeedsSet(double.NaN, 720));

    [Fact]
    public void The_same_width_is_not_set_again() => Assert.False(Sizing.NeedsSet(720, 720));

    [Fact]
    public void A_different_width_is_set() => Assert.True(Sizing.NeedsSet(520, 720));

    [Fact]
    public void A_sub_pixel_difference_does_not_earn_a_layout_pass() => Assert.False(Sizing.NeedsSet(719.7, 720));
}
