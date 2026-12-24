using System.Text.RegularExpressions;

namespace HospitalManagement.UnitTests.Architecture;

/// <summary>
/// Architecture rules that a code review could miss. They read the source, so they fail the build the moment a
/// rule is broken, before any behavior test notices (ARCHITECTURE.md §1 and §3).
/// </summary>
public class ArchitectureRulesTests
{
    private static readonly DirectoryInfo Backend = FindBackend();

    /// <summary>ARCHITECTURE D-9: which patient's data a caller may reach is decided only by IPatientAccessPolicy.</summary>
    [Theory]
    [InlineData("GetCurrentPatientIdAsync")]
    [InlineData("IsInRole(")]
    [InlineData("IsStaff")]
    [Trait("Risk", "R-001")]
    [Trait("Risk", "R-002")]
    [Trait("Risk", "R-003")]
    public void Controllers_DoNotDecideOwnershipThemselves(string forbidden)
    {
        var files = SourceFiles("api/Controllers", "api/Infrastructure").ToList();
        Assert.NotEmpty(files); // a moved folder must not make the rule pass on nothing (assertion rule 4)
        var offenders = files
            .Where(f => File.ReadAllText(f.FullName).Contains(forbidden))
            .Select(f => f.Name)
            .ToList();

        Assert.True(offenders.Count == 0,
            $"'{forbidden}' used in {string.Join(", ", offenders)}: ask IPatientAccessPolicy instead.");
    }

    /// <summary>ARCHITECTURE D-16: services return DTOs, never EF entities.</summary>
    [Fact]
    [Trait("Risk", "R-054")]
    public void ServiceInterfaces_DoNotExposeEntities()
    {
        var entityNames = SourceFiles("Domain/Entities")
            .Select(f => Path.GetFileNameWithoutExtension(f.Name))
            .ToArray();
        var contracts = SourceFiles("Services")
            .Where(f => f.Name.StartsWith('I') && f.Name.EndsWith("Service.cs", StringComparison.Ordinal))
            .ToList();
        Assert.NotEmpty(entityNames);
        Assert.NotEmpty(contracts);
        var offenders = contracts
            .SelectMany(f => File.ReadAllLines(f.FullName)
                .Where(line => line.TrimStart().StartsWith("Task<", StringComparison.Ordinal)
                            || line.TrimStart().StartsWith("ValueTask<", StringComparison.Ordinal))
                .Where(line => entityNames.Any(e => line.Contains($"<{e}>") || line.Contains($"<{e}?>")
                                                     || line.Contains($"<IEnumerable<{e}>>")))
                .Select(line => $"{f.Name}: {line.Trim()}"))
            .Where(line => !line.Contains("INotificationService"))
            .ToList();

        Assert.True(offenders.Count == 0, "Entities in service contracts:\n" + string.Join("\n", offenders));
    }

    /// <summary>
    /// ARCHITECTURE D-8: a side effect is never made directly by a change; it goes through the outbox. So the e-mail or
    /// SMS gateway may be named only by an outbox handler (IOutboxHandler), by the gateways that implement it, and in a
    /// DI registration (Add...&lt;IEmailService, ...&gt;). Any other mention fails: a constructor or primary-constructor
    /// parameter, [FromServices], GetRequiredService&lt;IEmailService&gt;, a generic wrapper, or code outside a class.
    /// </summary>
    [Fact]
    [Trait("Risk", "R-042")]
    public void Gateways_AreUsedOnlyByOutboxHandlers()
    {
        var gateway = new Regex(@"\bI(?:Email|Sms)Service\b");
        var registration = new Regex(@"\bAdd\w*<\s*I(?:Email|Sms)Service\b");
        var handlers = new List<string>();
        var offenders = new List<string>();
        foreach (var file in SourceFiles("Services", "api"))
        {
            // Comments (a <see cref="IEmailService"/>) name the type without using it.
            var code = Regex.Replace(File.ReadAllText(file.FullName), @"//.*$", "", RegexOptions.Multiline);
            var text = registration.Replace(code, "Add<registered");
            var outside = text;
            foreach (var c in Classes(text))
            {
                outside = outside.Replace(c.Whole, "", StringComparison.Ordinal);
                var named = gateway.IsMatch(c.Header + c.Body) && !gateway.IsMatch(c.Bases); // not a gateway itself
                var handler = Regex.IsMatch(c.Bases, @"\bIOutboxHandler\b");
                if (named && handler) handlers.Add(c.Name);
                if (named && !handler) offenders.Add($"{file.Name}: class {c.Name}");
            }
            if (gateway.IsMatch(Regex.Replace(outside, @"\binterface\s+I(?:Email|Sms)Service\b", "")))
                offenders.Add($"{file.Name}: outside a class");
        }

        Assert.Contains("AppointmentNotificationHandler", handlers); // positive control (assertion rule 4)
        Assert.True(offenders.Count == 0,
            "These name the e-mail or SMS gateway but are not outbox handlers; enqueue an outbox message instead " +
            "(ARCHITECTURE D-8):\n" + string.Join("\n", offenders));
    }

    /// <summary>
    /// ARCHITECTURE D-16 and D-8: every change a service makes is audited. Every public service method that saves to the
    /// database (SaveChangesAsync, itself or through a private helper of its class) calls IAuditService.LogAsync, itself
    /// or through such a helper; whatever its name or return type. A LogAsync in one branch only is not seen (known limit).
    /// </summary>
    // Break exception: only the expected count changed, for the two admission writes this PR adds (transfer, change of the responsible doctor); the offenders check is unchanged, and AdmissionServiceTests asserts each of their audit entries.
    [Fact]
    [Trait("Risk", "R-013")]
    public void ServiceWrites_AreAudited()
    {
        var writes = new List<string>();
        var offenders = new List<string>();
        // The audit store and the outbox are the infrastructure of a change (they write the audit entry and the message in
        // the change's own transaction, and record delivery), not business changes.
        var infrastructure = new[] { "AuditService", "Outbox" };
        foreach (var file in SourceFiles("Services").Where(f => !f.Name.StartsWith('I') && !infrastructure.Contains(f.Directory!.Name)))
        {
            var text = File.ReadAllText(file.FullName);
            var helpers = Regex.Matches(text, @"private\s+(?:static\s+)?(?:async\s+)?[\w<>?,\s]+?\s+(\w+)\s*\(")
                .Select(m => (Name: m.Groups[1].Value, Body: MethodBody(text, m.Index + m.Length)))
                .ToList();
            bool Reaches(string body, string call) => body.Contains(call, StringComparison.Ordinal)
                || helpers.Any(h => h.Body.Contains(call, StringComparison.Ordinal) && body.Contains(h.Name + "(", StringComparison.Ordinal));
            foreach (Match method in Regex.Matches(text, @"public\s+(?:virtual\s+|override\s+)?(?:async\s+)?[\w<>?,\[\]\s]+?\s+(\w+)\s*\("))
            {
                var body = MethodBody(text, method.Index + method.Length);
                var name = $"{file.Name}: {method.Groups[1].Value}";
                var saves = Reaches(body, "SaveChangesAsync(");
                if (saves) writes.Add(name);
                if (saves && !Reaches(body, "LogAsync(")) offenders.Add(name);
            }
        }

        Assert.Contains("AppointmentService.cs: CancelAsync", writes); // positive control: the scan finds the writes
        // The service methods that save, on 2026-11-30, and on 2026-12-07 the patient's delete replaced by archive and
        // restore (both audited, Q-095 I), and on 2026-12-09 signing a medical record and deleting a draft (both
        // audited, R-100, R-105), and on 2026-12-10 a nurse's profile and her assignments (all audited, R-109, R-112), and
        // on 2026-12-18 an addendum and a correction request's request, accept, refuse and withdraw (all audited, Q-167), and
        // on 2026-12-22 an emergency access's grant and early end (both audited, Q-172), and on 2026-12-23 an admission,
        // its discharge, cancellation and corrected discharge (all audited, F-22), and on 2026-12-24
        // a stay's transfer and change of its responsible doctor (both audited, Q-178, Q-187). A new one changes this number on
        // purpose: review its audit.
        Assert.Equal(ServiceWrites, writes.Count);
        Assert.True(offenders.Count == 0, "Service writes without an audit entry:\n" + string.Join("\n", offenders));
    }

    private const int ServiceWrites = 42;

    /// <summary>
    /// The classes of a C# file: name, header (with a primary constructor's parameters), base list, body and the whole
    /// text (text heuristics, enough for the rules above).
    /// </summary>
    private static IEnumerable<(string Name, string Header, string Bases, string Body, string Whole)> Classes(string text) =>
        Regex.Matches(text, @"\bclass\s+(\w+)(\s*\([^)]*\))?\s*(?::\s*([^{\n]+))?")
            .Select(m =>
            {
                var body = BodyAt(text, m.Index + m.Length);
                var bodyStart = body.Length > 0 ? text.IndexOf(body, m.Index, StringComparison.Ordinal) : m.Index + m.Length;
                return (m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value, body, text[m.Index..(bodyStart + body.Length)]);
            });

    /// <summary>A method's body: its block, or for an expression body (=> ...;) the text up to the semicolon.</summary>
    private static string MethodBody(string text, int from)
    {
        var block = text.IndexOf('{', from);
        var arrow = text.IndexOf("=>", from, StringComparison.Ordinal);
        if (arrow >= 0 && (block < 0 || arrow < block))
        {
            var end = text.IndexOf(';', arrow);
            return end < 0 ? text[arrow..] : text[arrow..(end + 1)];
        }
        return BodyAt(text, from);
    }

    /// <summary>The text from the first '{' at or after <paramref name="from"/> to its matching '}'.</summary>
    private static string BodyAt(string text, int from)
    {
        var start = text.IndexOf('{', from);
        if (start < 0) return "";
        var depth = 0;
        for (var i = start; i < text.Length; i++)
        {
            if (text[i] == '{') depth++;
            else if (text[i] == '}' && --depth == 0) return text[start..(i + 1)];
        }
        return text[start..];
    }

    private static IEnumerable<FileInfo> SourceFiles(params string[] folders) =>
        folders.SelectMany(folder => new DirectoryInfo(Path.Combine(Backend.FullName, folder))
            .EnumerateFiles("*.cs", SearchOption.AllDirectories)
            .Where(f => !f.FullName.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
                     && !f.FullName.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")));

    private static DirectoryInfo FindBackend()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "backend.sln"))) return dir;
        throw new InvalidOperationException("backend.sln not found above " + AppContext.BaseDirectory);
    }
}
