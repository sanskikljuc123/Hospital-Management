using HospitalManagement.Tests.Ordering;

namespace HospitalManagement.UnitTests.TestOrdering;

/// <summary>
/// R-072, Q-044, Q-048: the order of a shuffled run depends only on the seed, so a nightly failure repeats with
/// HM_TEST_SEED=&lt;seed&gt;.
/// </summary>
public class TestOrderTests
{
    private static readonly string[] Keys = ["a", "b", "c", "d", "e", "f", "g", "h", "i", "j"];

    // Assertion rule 14 exception: the expected orders are the ones the first run produced (2026-11-30), pinned so that a
    // change to the sort, the algorithm or the use of the seed, any of which stops last night's seed from repeating its
    // order, fails here.
    [Theory]
    [InlineData(1, new[] { "g", "i", "e", "b", "j", "h", "f", "d", "a", "c" })]
    [InlineData(2, new[] { "c", "f", "e", "i", "j", "a", "g", "b", "d", "h" })]
    [Trait("Risk", "R-072")]
    public void Shuffle_FixedSeed_GivesThePinnedOrder(int seed, string[] expected) =>
        Assert.Equal(expected, TestOrder.Shuffle(Keys, k => k, seed));

    [Fact]
    [Trait("Risk", "R-072")]
    public void Shuffle_FixedSeed_IsNotTheSortedOrder() =>
        Assert.NotEqual(Keys, TestOrder.Shuffle(Keys, k => k, 1));

    [Fact]
    [Trait("Risk", "R-072")]
    public void Shuffle_TwoSeeds_GiveDifferentOrders() =>
        Assert.NotEqual(TestOrder.Shuffle(Keys, k => k, 1), TestOrder.Shuffle(Keys, k => k, 2));

    [Fact]
    [Trait("Risk", "R-072")]
    public void Shuffle_InputInAnotherOrder_GivesTheSameOrder() =>
        Assert.Equal(TestOrder.Shuffle(Keys, k => k, 1), TestOrder.Shuffle(Keys.Reverse(), k => k, 1));

    [Fact]
    [Trait("Risk", "R-072")]
    public void Shuffle_HundredItems_IsAPermutation()
    {
        var items = Enumerable.Range(0, 100).Select(i => $"item{i:000}").ToList();

        var shuffled = TestOrder.Shuffle(items, k => k, 7);

        Assert.Equal(items, shuffled.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(new object[] { new string[0] })]
    [InlineData(new object[] { new[] { "only" } })]
    [Trait("Risk", "R-072")]
    public void Shuffle_EmptyOrSingle_ReturnsItUnchanged(string[] input) =>
        Assert.Equal(input, TestOrder.Shuffle(input, k => k, 5));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [Trait("Risk", "R-072")]
    public void ParseSeed_UnsetOrBlank_UsesTheGeneratedSeed(string? raw) =>
        Assert.Equal((7, true), TestOrder.ParseSeed(raw, () => 7));

    [Theory]
    [InlineData("42", 42)]
    [InlineData(" 42 ", 42)]
    [InlineData("-5", -5)]
    [InlineData("2147483647", 2147483647)] // the largest seed flaky.yml draws (shuf -i 1-2147483647)
    [Trait("Risk", "R-072")]
    public void ParseSeed_WholeNumber_UsesIt(string raw, int expected) =>
        Assert.Equal((expected, false), TestOrder.ParseSeed(raw, () => 7));

    [Theory]
    [InlineData("abc")]
    [InlineData("4.2")]
    [InlineData("2147483648")] // one above int.MaxValue (rule 6)
    [Trait("Risk", "R-072")]
    public void ParseSeed_NotAWholeNumber_Throws(string raw)
    {
        var error = Assert.Throws<InvalidOperationException>(() => TestOrder.ParseSeed(raw, () => 7));

        Assert.Equal($"HM_TEST_SEED must be a whole number, got '{raw}'", error.Message);
    }
}
