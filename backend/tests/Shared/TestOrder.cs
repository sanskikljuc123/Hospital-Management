using System.Globalization;

namespace HospitalManagement.Tests.Ordering;

/// <summary>
/// The order of a shuffled run (R-072, Q-044, Q-048) depends only on HM_TEST_SEED, so a failure seen at night repeats
/// with the same seed. Compiled into both test projects on every build; only a build with -p:ShuffleTests=true uses it
/// (TestOrder.props, ShuffledTestFramework).
/// </summary>
public static class TestOrder
{
    public const string SeedVariable = "HM_TEST_SEED";

    /// <summary>
    /// Sorts by key (ordinal: the same on every machine and culture; never string.GetHashCode, which differs per
    /// process), then Fisher–Yates with Random(seed). The keys must be unique, or ties keep the order they came in.
    /// </summary>
    public static IReadOnlyList<T> Shuffle<T>(IEnumerable<T> items, Func<T, string> key, int seed)
    {
        var list = items.OrderBy(key, StringComparer.Ordinal).ToList();
        var random = new Random(seed);
        for (var i = list.Count - 1; i > 0; i--)
        {
            var j = random.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
        return list;
    }

    /// <summary>Unset or blank: a generated seed, which the framework prints. Anything else must be a whole number.</summary>
    public static (int Seed, bool Generated) ParseSeed(string? raw, Func<int> generate)
    {
        ArgumentNullException.ThrowIfNull(generate);
        if (string.IsNullOrWhiteSpace(raw)) return (generate(), true);
        return int.TryParse(raw.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var seed)
            ? (seed, false)
            : throw new InvalidOperationException($"{SeedVariable} must be a whole number, got '{raw}'");
    }

    // Read once per test process, so every orderer and runner of one run uses the same seed.
    private static readonly Lazy<(int Seed, bool Generated)> Current =
        new(() => ParseSeed(Environment.GetEnvironmentVariable(SeedVariable), () => Random.Shared.Next()));

    public static int Seed => Current.Value.Seed;

    public static bool SeedGenerated => Current.Value.Generated;
}
