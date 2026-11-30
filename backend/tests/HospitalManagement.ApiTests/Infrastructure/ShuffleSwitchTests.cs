namespace HospitalManagement.ApiTests.Infrastructure;

/// <summary>
/// R-072, Q-048: the shuffled test framework is in the assembly only in a build with -p:ShuffleTests=true. A default
/// build (pull requests, G3; Stryker with stryker-config.auth.json, G9) keeps xUnit's own framework.
/// </summary>
[Collection(ApiCollection.Name)]
public class ShuffleSwitchTests
{
#if HM_SHUFFLE_TESTS
    private const string? Expected = "HospitalManagement.Tests.Ordering.ShuffledTestFramework";
#else
    private const string? Expected = null;
#endif

    [Fact]
    [Trait("Risk", "R-072")]
    public void Assembly_TestFrameworkAttribute_FollowsTheShuffleSwitch()
    {
        var framework = typeof(ShuffleSwitchTests).Assembly.GetCustomAttributesData()
            .Where(a => a.AttributeType.FullName == "Xunit.TestFrameworkAttribute")
            .Select(a => (string?)a.ConstructorArguments[0].Value)
            .SingleOrDefault();

        Assert.Equal(Expected, framework);
    }
}
