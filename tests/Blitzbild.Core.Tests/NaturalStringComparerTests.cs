using Blitzbild.Core.Files;

namespace Blitzbild.Core.Tests;

public sealed class NaturalStringComparerTests
{
    [Fact]
    public void SortsNumericSegmentsNaturally()
    {
        string[] input = ["IMG_10.jpg", "IMG_2.jpg", "IMG_1.jpg", "IMG_100.jpg", "IMG_20.jpg"];
        var sorted = input.OrderBy(x => x, NaturalStringComparer.Instance).ToArray();

        Assert.Equal(["IMG_1.jpg", "IMG_2.jpg", "IMG_10.jpg", "IMG_20.jpg", "IMG_100.jpg"], sorted);
    }

    [Fact]
    public void HandlesVeryLargeNumbersWithoutOverflow()
    {
        string[] input = ["999999999999999999999999999.jpg", "1000000000000000000000000000.jpg", "2.jpg"];
        var sorted = input.OrderBy(x => x, NaturalStringComparer.Instance).ToArray();

        Assert.Equal(["2.jpg", "999999999999999999999999999.jpg", "1000000000000000000000000000.jpg"], sorted);
    }

    [Fact]
    public void SortsCaseInsensitivelyWithDeterministicTieBreak()
    {
        string[] input = ["b_02.jpg", "A_10.jpg", "a_2.jpg", "B_1.jpg"];
        var sorted = input.OrderBy(x => x, NaturalStringComparer.Instance).ToArray();

        Assert.Equal(["a_2.jpg", "A_10.jpg", "B_1.jpg", "b_02.jpg"], sorted);
    }
}
