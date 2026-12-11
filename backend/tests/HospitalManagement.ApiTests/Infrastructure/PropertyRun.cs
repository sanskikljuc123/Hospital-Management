using System.Globalization;
using FsCheck;
using FsCheck.Fluent;
using Microsoft.FSharp.Core;

namespace HospitalManagement.ApiTests.Infrastructure;

/// <summary>
/// Runs a property test (TEST_STRATEGY §4, Property tests; ARCHITECTURE D-17, Q-141): FsCheck generates the cases from one
/// seed, the same on every pull request, Stryker and red-evidence run; the nightly job <c>property-seeds</c>
/// (flaky.yml) sets <see cref="SeedVariable"/> to a new seed. A failure throws with the original and the shrunk case,
/// the assertion that failed and the seed that repeats it (assertion rule 19).
/// </summary>
public static class PropertyRun
{
    public const string SeedVariable = "HM_PROPERTY_SEED";

    /// <summary>The seed of every run that sets none (Q-141 1).</summary>
    public const int DefaultSeed = 20261210;

    // FsCheck's splittable generator needs an odd gamma; fixed, so the seed alone names the run.
    private const ulong Gamma = 0x9E3779B97F4A7C15UL;

    /// <summary>The seed in <paramref name="raw"/>: the default when it is unset or blank, otherwise a whole number.</summary>
    public static int ParseSeed(string? raw) =>
        string.IsNullOrWhiteSpace(raw) ? DefaultSeed
        : int.TryParse(raw.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var seed) ? seed
        : throw new InvalidOperationException($"{SeedVariable} must be a whole number, got '{raw}'");

    public static int Seed { get; } = ParseSeed(Environment.GetEnvironmentVariable(SeedVariable));

    /// <summary>Checks <paramref name="body"/> on <paramref name="cases"/> generated cases; it asserts with xUnit.</summary>
    public static void Check<T>(string property, int cases, Arbitrary<T> generated, Func<T, Task> body)
    {
        // FsCheck's failure message starts with this name, so it holds the seed and the command that repeats the run,
        // then the original and the shrunk case and the assertion that failed (rule 19).
        var config = Config.QuickThrowOnFailure
            .WithMaxTest(cases)
            .WithName($"{property} [{SeedVariable}={Seed}; repeat: {SeedVariable}={Seed} dotnet test " +
                      "backend/tests/HospitalManagement.ApiTests --filter Category=Property]")
            .WithReplay(FSharpOption<Replay>.Some(new Replay(new Rnd((ulong)(uint)Seed, Gamma), FSharpOption<int>.None)));
        // Task.Run: the body is awaited off xUnit's synchronization context, so blocking on it cannot deadlock.
        Prop.ForAll(generated, (T value) => Task.Run(() => body(value)).GetAwaiter().GetResult()).Check(config);
    }
}
