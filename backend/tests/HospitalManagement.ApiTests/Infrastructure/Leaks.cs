using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HospitalManagement.ApiTests.Infrastructure;

/// <summary>
/// What must not appear in an error body or a log line (SECURITY_TESTING §6, BUSINESS_FLOWS §5). Every pattern is
/// shown to match by DataExposureTests.LeakPatterns_FindEachKindInASample (assertion rule 4).
/// </summary>
public static partial class Leaks
{
    public sealed record Finding(string Kind, string Match);

    private static readonly (string Kind, Regex Pattern)[] Secrets =
    [
        ("JWT", Jwt()),
        ("Bearer value", BearerValue()),
        ("token claims", TokenClaims()),
        ("password", Password()),
    ];

    private static readonly (string Kind, Regex Pattern)[] Internals =
    [
        ("stack frame", StackFrame()),
        ("source line", SourceLine()),
        ("exception type", ExceptionType()),
        ("database error", DatabaseError()),
        ("SQL", Sql()),
        ("connection string", ConnectionString()),
    ];

    /// <summary>Tokens, token claims, passwords and the known secrets (at least 8 characters) in a log text.</summary>
    public static IReadOnlyList<Finding> InLog(string text, IEnumerable<string> known) => Find(text, Secrets, known);

    /// <summary>As <see cref="InLog"/>, and also stack frames, exception types, SQL, database errors, connection strings.</summary>
    public static IReadOnlyList<Finding> InErrorBody(string text, IEnumerable<string> known) =>
        Find(text, Secrets.Concat(Internals), known);

    private static List<Finding> Find(string text, IEnumerable<(string Kind, Regex Pattern)> patterns, IEnumerable<string> known) =>
        patterns.SelectMany(p => p.Pattern.Matches(text).Select(m => new Finding(p.Kind, m.Value)))
            .Concat(known.Where(s => s.Length >= 8 && text.Contains(s, StringComparison.Ordinal))
                .Select(s => new Finding("known secret", s[..8] + "…")))
            .ToList();

    [GeneratedRegex(@"eyJ[A-Za-z0-9_-]{8,}\.eyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]*", RegexOptions.CultureInvariant)]
    private static partial Regex Jwt();

    [GeneratedRegex(@"Bearer\s+[A-Za-z0-9._~+/=-]{8,}", RegexOptions.CultureInvariant)]
    private static partial Regex BearerValue();

    [GeneratedRegex(@"""realm_access""", RegexOptions.CultureInvariant)]
    private static partial Regex TokenClaims();

    [GeneratedRegex(@"\b(?:password|pwd)\s*=\s*[^;\s""]+", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Password();

    [GeneratedRegex(@"\bat [\w.`<>\[\],]+\(", RegexOptions.CultureInvariant)]
    private static partial Regex StackFrame();

    [GeneratedRegex(@" in \S+:line \d+", RegexOptions.CultureInvariant)]
    private static partial Regex SourceLine();

    [GeneratedRegex(@"\b\w*Exception\b", RegexOptions.CultureInvariant)]
    private static partial Regex ExceptionType();

    [GeneratedRegex(@"\b(?:Npgsql|SqlState|violates (?:foreign key|unique|exclusion|check) constraint)\b",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex DatabaseError();

    [GeneratedRegex(@"\b(?:SELECT\b.+\bFROM|INSERT\s+INTO|UPDATE\b.+\bSET|DELETE\s+FROM)\b",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Sql();

    [GeneratedRegex(@"\b(?:Host|Server|Port|Database|Username|User ID)\s*=\s*[^;\s""]+",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex ConnectionString();
}

/// <summary>R-017 checks on a ProblemDetails body: an allowlist of members (rule 4 prefers it) and the leak patterns.</summary>
public static class ErrorBody
{
    /// <summary>
    /// RFC 9457 members and the two extensions ASP.NET Core adds (traceId; errors for validation). A 500 body may hold
    /// nothing else (Q-047); a new member is reviewed, not passed.
    /// </summary>
    private static readonly string[] AllowedMembers = ["type", "title", "status", "detail", "instance", "traceId", "errors"];

    public static JsonElement AssertRevealsNothing(HttpResponseMessage response, string body, HttpStatusCode expected,
        IEnumerable<string> known)
    {
        Assert.Equal(expected, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var document = JsonDocument.Parse(body);
        var problem = document.RootElement.Clone();
        var members = problem.EnumerateObject().Select(p => p.Name).ToList();
        Assert.Contains("status", members); // positive control: the allowlist below runs over the real members
        Assert.Empty(members.Except(AllowedMembers, StringComparer.Ordinal));
        Assert.Equal((int)expected, problem.GetProperty("status").GetInt32());
        Assert.Empty(Leaks.InErrorBody(body, known));
        return problem;
    }

    /// <summary>
    /// A refusal with its reason (assertion rule 21): the status alone can come from another check, so the test names
    /// the `detail` it expects, as a literal from the requirement (rule 2).
    /// </summary>
    public static async Task<JsonElement> AssertRefusedAsync(HttpResponseMessage response, HttpStatusCode expected, string detail)
    {
        var problem = AssertRevealsNothing(response, await response.Content.ReadAsStringAsync(), expected, []);
        AssertDetail(problem, detail);
        return problem;
    }

    /// <summary>
    /// The problem's detail is <paramref name="detail"/>, for a body already checked by <see cref="AssertRevealsNothing"/>
    /// (with its own known secrets). A missing detail fails with the detail that was expected, not a bare
    /// KeyNotFoundException (assertion rule 21, R-061).
    /// </summary>
    public static void AssertDetail(JsonElement problem, string detail)
    {
        Assert.True(problem.TryGetProperty("detail", out var actual), $"The problem has no detail; expected \"{detail}\".");
        Assert.Equal(detail, actual.GetString());
    }

    /// <summary>The text a person reads in the body (title, detail), parsed, so JSON escaping cannot hide a match.</summary>
    public static string ReadableText(JsonElement problem) => string.Join("\n",
        new[] { "title", "detail" }.Select(name => problem.TryGetProperty(name, out var value) ? value.GetString() : null));
}
