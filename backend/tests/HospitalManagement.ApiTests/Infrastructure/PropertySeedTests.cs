namespace HospitalManagement.ApiTests.Infrastructure;

/// <summary>
/// The seed of the property tests (Q-141 1, R-113): unset or blank on pull requests gives the fixed default, so every run
/// replays the same cases; the nightly job's number is used as it is; anything else fails loudly instead of silently
/// falling back to the default.
/// </summary>
public class PropertySeedTests
{
    // Break exception: tests the test infrastructure (seed parsing); no production control to break.
    [Theory]
    [InlineData(null, 20261210)]
    [InlineData(" ", 20261210)]
    [InlineData("42", 42)]
    [InlineData(" -7 ", -7)]
    [Trait("Risk", "R-113")]
    public void ParseSeed_UnsetOrBlankIsTheDefault_ANumberIsUsed(string? raw, int expected)
    {
        Assert.Equal(expected, PropertyRun.ParseSeed(raw));
    }

    // Break exception: tests the test infrastructure (seed parsing); no production control to break.
    [Theory]
    [InlineData("x")]
    [InlineData("1.5")]
    [InlineData("99999999999")]
    [Trait("Risk", "R-113")]
    public void ParseSeed_OtherText_IsRefusedWithTheVariablesName(string raw)
    {
        var refused = Assert.Throws<InvalidOperationException>(() => PropertyRun.ParseSeed(raw));

        Assert.Equal($"HM_PROPERTY_SEED must be a whole number, got '{raw}'", refused.Message);
    }
}
