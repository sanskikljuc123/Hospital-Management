#!/usr/bin/env python3
"""Quality gate G4 (g): the assertion rules a script can check (docs/testing/TEST_STRATEGY.md §4, Assertion rules).

The 21 rules are mandatory for every test. Most need judgement (is this the business result? is the oracle
independent?) and are checked in review by qe-reviewer and the code owner. These five show in the text of a test
and are checked here, on every pull request:

  rule 7   Assert.All, or a foreach (for...of) with an assertion in it, over a collection with no NotEmpty, Single,
           Contains, or Equal to a non-zero value on that collection earlier in the test: both pass on an empty one.
  rule 12  IsCompleted asserted with no IsFaulted, IsCompletedSuccessfully or RanToCompletion asserted next to it
           (IsCompleted is also true for a faulted task).
  rule 15  an assertion inside if / else / switch / case / catch, or inside a try that has a catch (the catch can
           swallow its failure), and an early return / continue inside a branch with assertions after it. A
           try/finally is not a branch. Assert.Fail is allowed in a branch: a failure path is the point of it.
  rule 16  a lower bound where the exact value is known: > or >= (or a number < / <= the value) in Assert.True /
           False, Assert.NotEqual(0, ...), toBeGreaterThan(OrEqual) in a component test; and a partial body:
           toMatchObject on a submitted body (mock.calls, a received request body) or expect.objectContaining.
  rule 19  Assert.True / Assert.False without a message, or with an empty or null one.
  rule 13  (its simplest case) a test with no assertion at all: no Assert / expect in its body, and no call to a method
           or function, in any test file, that asserts (directly, through another helper, or with Assert.Fail).
           Helpers are matched by name only, so a test that calls an unrelated method of the same name passes, and an
           arrange helper that asserts its own precondition (TestData's Assert.Equal(Created, ...)) counts as the test's
           assertion: a test that only arranges through such helpers is not caught.

In the API and E2E tests (backend/tests/HospitalManagement.ApiTests, e2e), where a test reads HTTP answers:

  rule 21  a refusal asserted by its status alone: Assert.Equal with a 4xx status (a HttpStatusCode or
           StatusCodes.Status4xx name, a 4xx number, or a cast of a variable named expected...) and no other
           assertion in the same method on the answer's body or headers (its content, detail, title, errors, a
           problem, the WWW-Authenticate header, or a helper such as ErrorBody or AssertProblemAsync). The same
           status can come from another check, so the test must name the reason it expects.
  rule 5   (a test method only) a write (POST, PUT, PATCH, DELETE) that is refused, with nothing read again after
           the refusal: no Get / Count / Find / Single / Any / ... Async call, no database, outbox, audit or
           notification read, so a refusal that still changed something passes.
  rule 18  an HTTP call whose status is thrown away: `await api.DeleteAsync(...)` as a statement, `_ = await ...`,
           or a (_, body) deconstruction of an E2E answer. Setup that silently failed then fails a later step, for
           another reason, or not at all. (GetFromJsonAsync throws on an error status and is not flagged.)
  rule 16  Assert.Contains / StartsWith / EndsWith of a literal in an error answer (its detail or title, or the
           body read as text): the whole message is known, so assert it with Equal.
  rule 21  (API tests) problem.GetProperty("detail"): a missing detail throws a KeyNotFoundException that names no control
           (R-061). New code uses ErrorBody.AssertRefusedAsync or ErrorBody.AssertDetail. The reads of 2026-12-21 are
           allowed per file (DETAIL_READ_BASELINE); a file with more is flagged on every read, a file with fewer asks for
           its baseline to be lowered, so a removed read cannot come back unseen.

A finding is accepted only with a comment on the assertion's line or directly above it (it covers the next
assertion within ten lines, and only that one):
    // Assertion rule N exception: <reason of at least ten characters>
The comment itself is checked too: a rule number outside 1-21 or a missing reason is a finding.

Heuristics on text, not a compiler. Known limits of rules 5, 16, 18 and 21: the reason of rule 21 is any assertion
after the status in the same method that mentions the body, a problem, a detail, errors, a title or headers, whatever
response it reads, and a theory whose expected status is a parameter not named expected... is not seen; rule 5 checks
only [Fact] and [Theory] methods, not E2E steps (a scenario spreads the act and its checks over steps), and any awaited
call after the refusal counts as reading again; rule 16 sees a message only when the literal and the detail, title or
body are on one line; rule 18 sees only a call whose result is discarded on the same line. Other known limits: an assertion inside a for or while loop is not flagged; a value
copied into a variable before it is asserted (var done = task.IsCompleted) is not followed; a TypeScript regular
expression literal containing a quote can hide the rest of its line. Reads files only. Exit code 1 when a rule is
broken. Usage: python3 -I scripts/check_assertion_rules.py
"""
import pathlib
import re
import sys

ROOT = pathlib.Path(__file__).resolve().parent.parent
API_TEST_FOLDER = "backend/tests/HospitalManagement.ApiTests/"
DETAIL_READ = re.compile(r"\.GetProperty\s*\(\s*\"detail\"\s*\)")
# Test owner P3, 2026-12-21 (RED_EVIDENCE 2026-12-08, R-061): the reads that existed then. Only ever lowered.
DETAIL_READ_BASELINE = {
    "backend/tests/HospitalManagement.ApiTests/Catalog/CatalogTests.cs": 3,
    "backend/tests/HospitalManagement.ApiTests/Catalog/PatientArchiveTests.cs": 6,
    "backend/tests/HospitalManagement.ApiTests/Catalog/PatientDuplicateTests.cs": 4,
    "backend/tests/HospitalManagement.ApiTests/Contracts/ErrorContractTests.cs": 5,
    "backend/tests/HospitalManagement.ApiTests/Contracts/FinalAppointmentMoveTests.cs": 1,
    "backend/tests/HospitalManagement.ApiTests/Contracts/RecordLinkedCorrectionTests.cs": 2,
    "backend/tests/HospitalManagement.ApiTests/Contracts/TimeZoneTests.cs": 1,
    "backend/tests/HospitalManagement.ApiTests/PropertyBased/RecordAnswerPropertyTests.cs": 1,
    "backend/tests/HospitalManagement.ApiTests/Reliability/ConcurrentRegistrationTests.cs": 1,
    "backend/tests/HospitalManagement.ApiTests/Reliability/PatientEmailMigrationTests.cs": 1,
    "backend/tests/HospitalManagement.ApiTests/Security/CareTeamAccessTests.cs": 1,
    "backend/tests/HospitalManagement.ApiTests/Security/DataExposureTests.cs": 1,
    "backend/tests/HospitalManagement.ApiTests/Security/DoctorAdministrationTests.cs": 4,
    "backend/tests/HospitalManagement.ApiTests/Security/NurseAdministrationTests.cs": 4,
    "backend/tests/HospitalManagement.ApiTests/Security/PatientEmailChangeTests.cs": 6,
    "backend/tests/HospitalManagement.ApiTests/Security/RecordAuthorTests.cs": 2,
    "backend/tests/HospitalManagement.ApiTests/Security/UserAutoLinkTests.cs": 4,
    "backend/tests/HospitalManagement.ApiTests/Security/UserLinkTests.cs": 6,
}
SKIPPED_DIRS = {"bin", "obj", "node_modules", ".git", "worktrees"}

EXCEPTION = re.compile(r"Assertion rule (\d+) exception:(.*)")
EXCEPTION_WINDOW = 10
ASSERTION = re.compile(r"\bAssert\.(?!Fail\b)\w+\s*\(|\bexpect\s*\(|\bAssertions\.Expect\s*\(")
METHOD_START = re.compile(r"^\s*(?:\[(?:Fact|Theory|Given|When|Then)\b|(?:public|private|internal|protected)\s.*\()"
                          r"|^\s*(?:it|test)(?:\.\w+)*\s*\(")
HEADER = re.compile(r"^(else\s+if|if|switch|catch|foreach|for|while|else|try|finally|do|case\b[^:]*:|default\s*:)")
COUNT = re.compile(r"\b(?:Count|Length|GetArrayLength)\b|\.Data\[")
LOWER_BOUND = re.compile(r"(?:>=|>(?!=))\s*-?\d|\d\s*(?:<=|<(?!=))")
GENERIC = re.compile(r"(?<=\w)<[\w\s.,?\[\]]+>")
RULE_COUNT = 21

# Rules 5, 16, 18 and 21 on HTTP answers: only where the tests read them.
HTTP_TEST_FOLDERS = ("backend/tests/HospitalManagement.ApiTests/", "e2e/")
REFUSAL_STATUS = re.compile(
    r"\bAssert\.Equal\s*\(\s*(?:\(\s*HttpStatusCode\s*\)\s*(?:expected\w*|4\d\d)"
    r"|HttpStatusCode\.(?:BadRequest|Unauthorized|PaymentRequired|Forbidden|NotFound|MethodNotAllowed|NotAcceptable|"
    r"Conflict|Gone|PreconditionFailed|RequestEntityTooLarge|UnsupportedMediaType|UnprocessableEntity|"
    r"UnprocessableContent|TooManyRequests)\b|StatusCodes\.Status4\d\d\w*|4\d\d)\s*,")
REFUSAL_REASON = re.compile(r"Content\b|ReadAs\w*Async|ErrorBody\.|AssertProblem|AssertRefused|[Pp]roblem|[Dd]etail|"
                            r"\berrors\b|\bErrors\b|[Bb]ody\b|\bTitle\b|\btitle\b|WwwAuthenticate|Headers")
HTTP_CALL = r"\.(?:Get|Post|Put|Patch|Delete|Send)(?:Text|AsJson)?Async\s*\("
WRITE_CALL = re.compile(r"\.(?:Post|Put|Patch|Delete)(?:AsJson)?Async\s*\(|HttpMethod\.(?:Post|Put|Patch|Delete)\b")
# After a refusal, any awaited call or data access that is not the answer's own body counts as reading again.
READ_AGAIN = re.compile(r"\b(?!ReadAs\w*Async|ReadFromJsonAsync|Assert\w*Async)\w+Async\s*(?:<[^<>()]*>)?\s*\("
                        r"|\bDb\b|DbContext|\.Set<|Outbox|Audit|Notification|Messages\b|Sent\b")
STATUS_OF = re.compile(r",\s*([A-Za-z_]\w*)\.StatusCode\s*\)")
DISCARDED_STATUS = re.compile(r"(?:\bvar\s*\(\s*_\s*,|\(\s*_\s*,\s*\w+\s*\)\s*=)\s*await\s+[\w.!()]+" + HTTP_CALL
                              + r"|^\s*(?:(?:else\s+)?if\s*\(.*\)\s*|else\s+)?(?:_\s*=\s*)?await\s+[\w.!()]+" + HTTP_CALL)
PARTIAL_MESSAGE = re.compile(r"\bAssert\.(?:Contains|StartsWith|EndsWith)\s*\(\s*\"[^\"]*\"\s*,\s*[^;]*"
                             r"(?:\"detail\"|\"title\"|\.Detail\b|\.Title\b|ReadAsStringAsync)")


def source_files(root=ROOT):
    """The test sources: backend and E2E C#, frontend component tests."""
    patterns = [("backend/tests", "*.cs"), ("e2e", "*.cs"), ("frontend-web/src", "*.test.ts"),
                ("frontend-web/src", "*.test.tsx")]
    for folder, pattern in patterns:
        for path in sorted((root / folder).rglob(pattern)):
            if not SKIPPED_DIRS.intersection(path.relative_to(root).parts):
                yield path


def code_mask(line):
    """For each character of the line: True when it is code, False inside a string literal or a // comment.
    Handles C# verbatim strings (@"...", where a backslash is literal and "" is a quote)."""
    mask, i, quote, verbatim = [True] * len(line), 0, None, False
    while i < len(line):
        c = line[i]
        if quote:
            mask[i] = False
            if verbatim and c == '"' and line[i + 1:i + 2] == '"':
                mask[i + 1] = False
                i += 2
                continue
            if not verbatim and c == "\\":
                if i + 1 < len(line):
                    mask[i + 1] = False
                i += 2
                continue
            if c == quote:
                quote, verbatim = None, False
        elif line.startswith("//", i):
            for j in range(i, len(line)):
                mask[j] = False
            break
        elif c in "\"'`":
            quote, verbatim = c, i > 0 and line[i - 1] == "@" and c == '"'
            mask[i] = False
        i += 1
    return mask


def code_only(line):
    """The line with string literals replaced by "" and without its // comment."""
    mask, out, in_string = code_mask(line), [], False
    for c, is_code in zip(line, mask):
        if is_code:
            if in_string:
                out.append('""')
                in_string = False
            out.append(c)
        elif not in_string and c in "\"'`" and not line.lstrip().startswith("//"):
            in_string = True
    if in_string:
        out.append('""')
    text = "".join(out)
    comment = line.find("//")
    while comment >= 0 and mask[comment] if comment < len(mask) else False:
        comment = line.find("//", comment + 1)
    return text


def comment_text(line):
    """The // comment of the line, or ''."""
    mask = code_mask(line)
    for i in range(len(line) - 1):
        if line.startswith("//", i) and not mask[i] and (i == 0 or mask[i - 1] or line[:i].strip() == ""):
            return line[i:]
    return ""


def arguments(text, open_index):
    """The top-level arguments of the call whose '(' is at open_index, or None when the call does not close."""
    depth, quote, args, current, i = 0, None, [], [], open_index
    while i < len(text):
        c = text[i]
        if quote:
            current.append(c)
            if c == "\\" and quote != "@":
                current.append(text[i + 1] if i + 1 < len(text) else "")
                i += 2
                continue
            if c == '"' and quote == "@" and text[i + 1:i + 2] == '"':
                current.append('"')
                i += 2
                continue
            if c == (quote if quote != "@" else '"'):
                quote = None
        elif c in "\"'`":
            quote = "@" if c == '"' and i > 0 and text[i - 1] == "@" else c
            current.append(c)
        elif c in "([{":
            depth += 1
            if depth > 1:
                current.append(c)
        elif c in ")]}":
            depth -= 1
            if depth == 0:
                args.append("".join(current).strip())
                return [a for a in args if a]
            current.append(c)
        elif c == "," and depth == 1:
            args.append("".join(current).strip())
            current = []
        else:
            current.append(c)
        i += 1
    return None


def matching_paren(code, open_index):
    """The index of the ')' that closes code[open_index], or None when it closes on a later line."""
    depth = 0
    for i in range(open_index, len(code)):
        if code[i] == "(":
            depth += 1
        elif code[i] == ")":
            depth -= 1
            if depth == 0:
                return i
    return None


def header_kind(keyword, condition):
    keyword = keyword.split()[0] if not keyword.startswith(("case", "default")) else keyword
    if keyword in ("if", "else", "switch", "catch") or keyword.startswith(("case", "default")):
        return "branch"
    if keyword == "try":
        return "try"
    if keyword == "foreach" or (keyword == "for" and re.search(r"\b(?:of|in)\b", condition or "")):
        root = re.search(r"\b(?:in|of)\s+(?:await\s+)?([A-Za-z_]\w*)", condition or "")
        return "foreach:" + (root.group(1) if root else "")
    return "block"  # for, while, do, finally


def statement_contexts(lines):
    """For each line: the set of block kinds it runs inside ('branch', 'try', 'foreach:<root>').
    Also returns the try blocks as (first line, last line, has a catch)."""
    stack = []  # (kind, first line index)
    contexts, tries = {}, []
    pending = None  # the kind the next statement or '{' belongs to
    open_header = None  # (kind keyword, condition so far, paren depth) of a condition spread over lines
    codes = [code_only(line) for line in lines]

    def push(kind, index):
        stack.append((kind, index))

    def pop(index):
        if not stack:
            return
        kind, start = stack.pop()
        if kind == "try":
            following = next((codes[j].strip() for j in range(index + 1, len(codes)) if codes[j].strip()), "")
            on_line = codes[index].split("}", 1)[1].strip() if "}" in codes[index] else ""
            tries.append((start, index, (on_line or following).startswith("catch")))

    def handle_rest(kind, rest, index, own):
        nonlocal pending
        rest = rest.strip()
        if not rest:
            pending = kind
        elif rest.startswith("{"):
            braces(rest, index, first=kind)
        else:
            own.add(kind)  # if (x) Assert.Equal(...);  case 1: Assert...
            braces(rest, index)

    def braces(text, index, first=None):
        for c in text:
            if c == "{":
                push(first or "block", index)
                first = None
            elif c == "}":
                pop(index)

    for index, code in enumerate(codes):
        stripped = code.strip()
        own = set()
        if not stripped:
            contexts[index] = {kind for kind, _ in stack}
            continue
        if open_header:
            keyword, condition, _ = open_header
            close = matching_paren("(" + condition + "\n" + stripped, 0)
            if close is None:
                open_header = (keyword, condition + "\n" + stripped, 0)
                contexts[index] = {kind for kind, _ in stack}
                continue
            full = ("(" + condition + "\n" + stripped)
            kind = header_kind(keyword, full[1:close])
            open_header = None
            contexts[index] = {k for k, _ in stack}
            handle_rest(kind, full[close + 1:], index, own)
            contexts[index] |= own
            continue

        if pending:
            kind, pending = pending, None
            if stripped.startswith("{"):
                contexts[index] = {k for k, _ in stack}
                braces(stripped, index, first=kind)
                continue
            own.add(kind)  # if (x) on the line before, then a single statement

        while stripped.startswith("}"):
            pop(index)
            stripped = stripped[1:].lstrip()
        contexts[index] = {k for k, _ in stack}

        header = HEADER.match(stripped)
        if header:
            keyword = header.group(1)
            rest = stripped[header.end():]
            if keyword.split()[0] in ("if", "switch", "catch", "foreach", "for", "while") or keyword == "else if":
                open_paren = rest.find("(")
                if open_paren < 0:
                    kind = header_kind(keyword, "")
                    handle_rest(kind, rest, index, own)
                else:
                    close = matching_paren(rest, open_paren)
                    if close is None:
                        open_header = (keyword, rest[open_paren + 1:], 0)
                    else:
                        kind = header_kind(keyword, rest[open_paren + 1:close])
                        after = re.sub(r"^\s*when\s*\(.*\)", "", rest[close + 1:])
                        handle_rest(kind, after, index, own)
            else:
                handle_rest(header_kind(keyword, ""), rest, index, own)
        else:
            braces(stripped, index)
        # A branch that starts later on the same line: "if (x) { y = 1; } else { Assert.Equal(1, y); }".
        later = re.search(r"(?<=[;}\s])(?:else\b|if\s*\(|catch\b|case\b[^:]*:)", stripped[1:])
        if later and ASSERTION.search(stripped[1 + later.end():]):
            own.add("branch")
        contexts[index] |= own
    return contexts, tries


def method_bounds(lines, index):
    start = next((b for b in range(index, max(-1, index - 80), -1) if METHOD_START.search(lines[b])),
                 max(0, index - 80))
    end = next((a for a in range(index + 1, min(len(lines), index + 80)) if METHOD_START.search(lines[a])),
               min(len(lines), index + 80))
    return start, end


def proves_content(code, root):
    """Does this line assert that the collection `root` has content (NotEmpty, Single, Contains, Equal to non-zero)?"""
    for call in re.finditer(r"\bAssert\.(NotEmpty|Single|Contains|Equal)\s*\(", code):
        args = arguments(code, call.end() - 1) or []
        mentions = [a for a in args if re.search(rf"\b{re.escape(root)}\b", a)]
        if not mentions:
            continue
        if call.group(1) != "Equal":
            return True
        expected = args[0].strip() if args else ""
        if expected != "0" and not re.search(rf"\b{re.escape(root)}\b", expected) and re.search(
                r"Count|Length|GetArrayLength", " ".join(mentions)) or expected.startswith(("new", "[")):
            return True
    if re.search(rf"\bexpect\(\s*{re.escape(root)}\b[^)]*\)\.(?:toHaveLength\((?!0\))|toContain|toContainEqual)", code):
        return True
    return False


def exceptions(lines, codes):
    """({line index of the excepted assertion: rules}, findings about malformed exception comments)."""
    excepted, findings = {}, []
    for index, line in enumerate(lines):
        match = EXCEPTION.search(comment_text(line))
        if not match:
            continue
        rule, reason = int(match.group(1)), match.group(2).strip()
        if not 1 <= rule <= RULE_COUNT:
            findings.append((index, "exception", f"names rule {rule}; the rules are 1-{RULE_COUNT} (TEST_STRATEGY, "
                                                 "Assertion rules)"))
            continue
        if len(reason) < 10:
            findings.append((index, "exception", f"an exception to rule {rule} needs its reason after the colon"))
            continue
        # A rule 18 exception is about a call whose status is thrown away, which is no assertion.
        target = next((j for j in range(index, min(index + EXCEPTION_WINDOW + 1, len(lines)))
                       if (DISCARDED_STATUS.search(codes[j]) if rule == 18 else
                           ASSERTION.search(codes[j]) or "Assert.All" in codes[j]
                           or re.search(r"\bAssert\w+Async\s*\(", codes[j])
                           or codes[j].lstrip().startswith("foreach"))),
                      None)
        if target is not None:
            excepted.setdefault(target, set()).add(rule)
    return excepted, findings


def check_file(path, text):
    lines = text.splitlines()
    codes = [code_only(line) for line in lines]
    excepted, findings = exceptions(lines, codes)
    contexts, tries = statement_contexts(lines)
    caught = {i for start, end, has_catch in tries if has_catch for i in range(start, end + 1)}
    flagged_loops = set()

    for index, code in enumerate(codes):
        context = contexts.get(index, set())
        is_assertion = bool(ASSERTION.search(code))

        # rule 15: branches, try with catch, early exits
        if is_assertion and ("branch" in context or index in caught):
            reason = ("assertion inside a try that has a catch: the catch can swallow its failure" if index in caught
                      and "branch" not in context else "assertion inside a branch that may not run")
            findings.append((index, 15, reason + "; use data rows or separate tests"))
        if "branch" in context and re.search(r"\b(?:return|continue)\s*;", code):
            _, end = method_bounds(lines, index)
            if any(ASSERTION.search(codes[j]) for j in range(index + 1, end)):
                findings.append((index, 15, "an early return skips the assertions after it; use separate tests"))

        # rule 7: foreach over a collection not proven non-empty
        for kind in context:
            if kind.startswith("foreach:") and is_assertion:
                root = kind.split(":", 1)[1]
                loop_line = next((j for j in range(index, -1, -1) if re.match(r"\s*(?:foreach|for)\b", codes[j])), index)
                if root and loop_line not in flagged_loops:
                    start, _ = method_bounds(lines, loop_line)
                    if not any(proves_content(codes[j], root) for j in range(start, loop_line)):
                        flagged_loops.add(loop_line)
                        findings.append((loop_line, 7, f"a loop with assertions over {root} passes on an empty "
                                                       "collection; assert NotEmpty, Single or Contains on it first"))

        # rule 12
        if ".IsCompleted" in code and is_assertion:
            nearby = [codes[j] for j in range(max(0, index - 3), min(len(codes), index + 4)) if ASSERTION.search(codes[j])]
            if not any(re.search(r"IsFaulted|IsCompletedSuccessfully|RanToCompletion|\.Status\b", c) for c in nearby):
                findings.append((index, 12, "IsCompleted is also true for a faulted task; assert IsFaulted is false too"))

        if path.suffix == ".cs":
            joined = "\n".join(lines[index:index + 15])
            mask = code_mask(lines[index])
            for call in re.finditer(r"\bAssert\.(True|False)\s*\(", lines[index]):
                if not mask[call.start()]:
                    continue  # inside a string or a comment
                args = arguments(joined, call.end() - 1)
                if args is not None and (len(args) < 2 or args[1].strip() in ('""', "null", "string.Empty", "''")):
                    findings.append((index, 19, f"Assert.{call.group(1)} without a message: say what was expected, "
                                                "or use Equal / Single / Contains"))
                if args:
                    condition = GENERIC.sub("", code_only(args[0]))
                    if LOWER_BOUND.search(condition) or (COUNT.search(condition) and re.search(r">=?", condition)):
                        findings.append((index, 16, "a lower bound where the exact value is known: assert the exact value"))
            if re.search(r"\bAssert\.NotEqual\s*\(\s*0\s*,", code):
                findings.append((index, 16, "NotEqual(0, ...) is a lower bound: assert the exact value"))
            if path.as_posix().startswith(HTTP_TEST_FOLDERS):
                findings.extend(http_answer_findings(lines, codes, index, code))

            for call in re.finditer(r"\bAssert\.All\s*\(", code):
                args = arguments("\n".join(codes[index:index + 15]), call.end() - 1)
                first = args[0].strip() if args else ""
                if first.startswith(("new", "[")):
                    continue  # a literal collection is not empty
                root = re.match(r"(?:await\s+)?\(?\s*(?:await\s+)?([A-Za-z_]\w*)", first)
                if not root:
                    continue
                start, _ = method_bounds(lines, index)
                if not any(proves_content(codes[j], root.group(1)) for j in range(start, index)):
                    findings.append((index, 7, f"Assert.All over {root.group(1)} passes on an empty collection; "
                                               "assert NotEmpty, Single or Contains on it first"))
        else:
            if re.search(r"\.(?:toBeGreaterThan|toBeGreaterThanOrEqual)\s*\(", code):
                findings.append((index, 16, "a lower bound where the exact value is known: use toBe / toHaveLength"))
            if "expect.objectContaining(" in code:
                findings.append((index, 16, "expect.objectContaining accepts missing and extra fields; "
                                            "compare the whole body"))
            if ".toMatchObject(" in code:
                target = re.search(r"expect\(\s*([^)]*)\)\s*\.toMatchObject", code)
                subject = target.group(1) if target else ""
                body_like = r"mock\.calls|received|\bbody\b|request\.json"
                variable = re.fullmatch(r"[A-Za-z_]\w*", subject.strip())
                assigned = variable and any(
                    re.search(rf"\b(?:const|let|var)\s+{variable.group(0)}\s*=.*(?:{body_like})", codes[j])
                    for j in range(max(0, index - 15), index))
                if re.search(body_like, subject) or assigned:
                    findings.append((index, 16, "toMatchObject on a submitted body accepts missing and extra fields; "
                                                "use toEqual on the whole body"))

    findings.extend(detail_read_findings(path, lines, excepted))
    return [(index, rule, message) for index, rule, message in findings
            if rule == "exception" or rule not in excepted.get(index, set())]


def detail_read_findings(path, lines, excepted):
    """Rule 21 (R-061): GetProperty("detail") in an API test beyond the file's baseline, or fewer than it (lower it). A
    read with an `Assertion rule 21 exception` is not counted."""
    name = pathlib.PurePath(path).as_posix()
    if not name.startswith(API_TEST_FOLDER):
        return []
    reads = [index for index, line in enumerate(lines) for match in DETAIL_READ.finditer(line)
             if match.start() < comment_start(line) and 21 not in excepted.get(index, set())]
    allowed = DETAIL_READ_BASELINE.get(name, 0)
    if len(reads) > allowed:
        return [(index, 21, f'GetProperty("detail") fails with a KeyNotFoundException that names no control when the '
                            f'detail is missing ({len(reads)} in this file, {allowed} allowed): use '
                            'ErrorBody.AssertRefusedAsync or ErrorBody.AssertDetail') for index in reads]
    if len(reads) < allowed:
        return [(0, 21, f'{len(reads)} GetProperty("detail") in this file, baseline {allowed}: lower its entry in '
                        f'DETAIL_READ_BASELINE (scripts/check_assertion_rules.py) to {len(reads)}')]
    return []


def comment_start(line):
    """Where a // comment starts in the line, or its length. A read in a string literal is never matched: its quotes are
    escaped (\\"detail\\") or doubled (""detail""); a read in an interpolated string ($"{x.GetProperty("detail")}") is code."""
    mask = code_mask(line)
    return next((i for i in range(len(line) - 1) if line.startswith("//", i) and not any(mask[i:])), len(line))


def stale_baseline(files):
    """Baseline entries whose file is gone: remove them, so a new file of that name does not inherit the allowance."""
    return [f"G4(g) {path}:1 rule 21: in DETAIL_READ_BASELINE but no such test file; remove the entry"
            for path in sorted(set(DETAIL_READ_BASELINE) - set(files))]


def attribute_lines(codes, start):
    """The line `start` and the attribute lines directly above it ([Fact], [Trait(...)], ...)."""
    index = start
    while index > 0 and (codes[index - 1].strip().startswith("[") or not codes[index - 1].strip()):
        index -= 1
    return range(index, start + 1)


def refused_write_findings(codes, index, start, end, response):
    """Rule 5, in a [Fact] or [Theory] only: the refused answer `response` comes from a write assigned earlier in the
    test, and nothing is read again after the refusal."""
    act = next((j for j in range(index - 1, start - 1, -1) if re.search(rf"\b{response}\s*=\s*await\b", codes[j])), None)
    is_test = any(CS_TEST_ATTRIBUTE.match(codes[j]) for j in attribute_lines(codes, start))
    if is_test and act is not None and WRITE_CALL.search(codes[act]) and not any(
            READ_AGAIN.search(codes[j]) for j in range(index + 1, end)):
        return [(index, 5, "a refused write with nothing read again after it: show that nothing changed "
                           "(the stored state, audit entries, outbox messages, notifications)")]
    return []


def http_answer_findings(lines, codes, index, code):
    """Rules 21, 5, 18 and 16 on one line of an API or E2E test: is a refusal asserted with its reason and its side
    effects, and is every HTTP status looked at?"""
    found = []
    refusal_helper = re.search(r"\b(?:ErrorBody\.)?Assert(?:Refused|Problem)\w*\s*\(\s*([A-Za-z_]\w*)\s*,\s*"
                               r"(?:HttpStatusCode\.\w+|\(HttpStatusCode\)\s*4\d\d)", code)
    if refusal_helper and not re.search(r"\bTask\b|\bstatic\b", code):
        start, end = method_bounds(lines, index)
        found.extend(refused_write_findings(codes, index, start, end, refusal_helper.group(1)))
    if REFUSAL_STATUS.search(code):
        start, end = method_bounds(lines, index)
        others = [codes[j] for j in range(index + 1, end)]  # the reason is asserted after the status, not before
        if not any(REFUSAL_REASON.search(other) for other in others
                   if ASSERTION.search(other) or re.search(r"\b(?:ErrorBody|AssertProblem\w*|AssertRefused\w*)\b", other)):
            found.append((index, 21, "a refusal asserted by its status alone: another check can give the same status; "
                                     "assert its reason too (the detail or errors, or the empty body of a role refusal)"))
        subject = STATUS_OF.search(code)
        if subject:
            found.extend(refused_write_findings(codes, index, start, end, subject.group(1)))
    if DISCARDED_STATUS.search(code):
        found.append((index, 18, "the HTTP status of this call is thrown away: assert it, so a setup or clean-up "
                                 "that failed is reported here and not by a later step"))
    # On the line as written: code_only blanks the "detail" literal the pattern looks for.
    if re.search(r"\bAssert\.(?:Contains|StartsWith|EndsWith)\s*\(", code) and PARTIAL_MESSAGE.search(lines[index]):
        found.append((index, 16, "part of an error message where the whole message is known: assert it with Equal"))
    return found


CS_TEST_ATTRIBUTE = re.compile(r"^\s*\[(?:Fact|Theory)\b")
CS_METHOD = re.compile(r"^\s*(?:\[[^\]]*\]\s*)*(?:(?:public|private|internal|protected|static|async|override|virtual|"
                       r"sealed|new)\s+)+[\w<>\[\],.?() ]*?\b(\w+)\s*(?:<[^<>()]*>)?\s*\(")
CS_LOCAL_FUNCTION = re.compile(r"^\s*(?:static\s+)?(?:async\s+)?(?:Task|void|[A-Z]\w*(?:<[^<>()]*>)?)\s+(\w+)\s*\(")
TS_FUNCTION = re.compile(r"^\s*(?:export\s+)?(?:async\s+)?function\s+(\w+)\s*[(<]"
                         r"|^\s*(?:export\s+)?(?:const|let)\s+(\w+)\s*=\s*(?:async\s*)?(?:\([^)]*\)|\w+)\s*(?::[^=]*)?=>")
TS_TEST = re.compile(r"^\s*(?:it|test)(?:\.\w+(?:\(.*?\))?)*\s*\(")
CALL = re.compile(r"\b(\w+)\s*(?:<[^<>()]*>)?\s*\(")
ASSERT_FAIL = re.compile(r"\bAssert\.Fail\s*\(")


def block(codes, start, open_char, close_char, column=0):
    """(index of the last line, text) of the block that opens with the first open_char at or after line `start`
    (from `column` on that line); a C# expression body (=> ...;) when '=>' comes first. None when it does not close."""
    depth, opened, parts = 0, False, []
    for index in range(start, len(codes)):
        code = codes[index][column:] if index == start else codes[index]
        if not opened and open_char == "{":
            arrow, brace = code.find("=>"), code.find("{")
            if arrow >= 0 and (brace < 0 or arrow < brace) and not code.strip().startswith("["):
                rest = [code[arrow:]]
                for j in range(index, len(codes)):
                    if j > index:
                        rest.append(codes[j])
                    if ";" in codes[j]:
                        return j, "\n".join(rest)
                return None
        for position, c in enumerate(code):
            if c == open_char:
                depth, opened = depth + 1, True
            elif c == close_char and opened:
                depth -= 1
                if depth == 0:
                    parts.append(code[:position + 1])
                    return index, "\n".join(parts)
        if opened:
            parts.append(code)
    return None


def definitions(path, codes):
    """{name: body} of every method or function in one file that a test could call."""
    found = {}
    for index, code in enumerate(codes):
        if path.suffix == ".cs":
            match = CS_METHOD.match(code) or CS_LOCAL_FUNCTION.match(code)
            name = match.group(1) if match else None
            if name in ("if", "for", "foreach", "while", "switch", "catch", "using", "return", "new", "await"):
                name = None
            found_block = block(codes, index, "{", "}") if name else None
        else:
            match = TS_FUNCTION.match(code)
            name = (match.group(1) or match.group(2)) if match else None
            found_block = None
            if name:
                found_block = block(codes, index, "{", "}") if "{" in code[match.end():] or code.rstrip().endswith(
                    "=>") else (index, code)
        if name and found_block:
            found.setdefault(name, []).append(found_block[1])
    return found


def asserts(body, asserting):
    """Assert.Fail counts here: in a helper it is how a wait with a deadline fails the test (rule 9)."""
    return (bool(ASSERTION.search(body) or ASSERT_FAIL.search(body))
            or any(name in asserting for name in CALL.findall(body)))


def no_assertion_findings(files):
    """Rule 13: a test with no assertion, directly or through a helper that asserts, passes whatever the code does."""
    parsed = {path: [code_only(line) for line in text.splitlines()] for path, text in files.items()}
    bodies = {}
    for path, codes in parsed.items():
        for name, found in definitions(pathlib.Path(path), codes).items():
            bodies.setdefault(name, []).extend(found)
    asserting, changed = set(), True
    while changed:
        changed = False
        for name, found in bodies.items():
            if name not in asserting and any(asserts(body, asserting) for body in found):
                asserting.add(name)
                changed = True

    findings = []
    for path, codes in parsed.items():
        lines = files[path].splitlines()
        suffix = pathlib.Path(path).suffix
        index, previous_end = 0, -1
        while index < len(codes):
            code = codes[index]
            start = None
            if suffix == ".cs" and CS_TEST_ATTRIBUTE.match(code):
                start = index
            elif suffix in (".ts", ".tsx") and TS_TEST.match(code) and not re.match(r"\s*(?:it|test)\.(?:todo|skip)\b", code):
                start = index
            if start is None:
                index += 1
                continue
            if suffix == ".cs":
                declaration = next((j for j in range(start, min(start + 15, len(codes)))
                                    if not codes[j].strip().startswith("[") and "(" in codes[j]), None)
                found = block(codes, declaration, "{", "}") if declaration is not None else None
            else:
                declaration = start
                found = block(codes, start, "(", ")", TS_TEST.match(code).end() - 1)
            if not found:
                index += 1
                continue
            end, body = found
            if not asserts(body, asserting):
                window = range(max(0, previous_end + 1, start - EXCEPTION_WINDOW), end + 1)  # not the test above
                excepted = any((m := EXCEPTION.search(comment_text(lines[j]))) and m.group(1) == "13"
                               and len(m.group(2).strip()) >= 10 for j in window)
                if not excepted:
                    findings.append((path, declaration, "the test has no assertion (directly or in a helper it "
                                                        "calls), so it passes whatever the code does"))
            index, previous_end = end + 1, end
    return findings


def check(files):
    """files: {path relative to the root: text}. Returns the findings as printable lines."""
    result = []
    for path, index, message in sorted(no_assertion_findings(files)):
        result.append(f"G4(g) {pathlib.PurePosixPath(path)}:{index + 1} rule 13: {message}")
    for path, text in sorted(files.items()):
        for index, rule, message in sorted(check_file(pathlib.Path(path), text), key=lambda f: f[0]):
            label = "exception comment" if rule == "exception" else f"rule {rule}"
            result.append(f"G4(g) {pathlib.PurePosixPath(path)}:{index + 1} {label}: {message}")
    return result


def main():
    files = {path.relative_to(ROOT).as_posix(): path.read_text(encoding="utf-8") for path in source_files()}
    findings = check(files) + stale_baseline(files)
    for finding in findings:
        print(finding)
    if findings:
        print(f"\nG4 (g) failed: {len(findings)} assertion-rule finding(s). Fix the test, or add "
              "'// Assertion rule N exception: <reason>' where the rule truly does not apply (TEST_STRATEGY, "
              "Assertion rules).")
        return 1
    print(f"G4 (g) passed: {len(files)} test files, rules 7, 12, 13 (a test with no assertion), 15, 16 and 19 checked, "
          "and in the API and E2E tests rules 5, 16, 18 and 21 on HTTP answers, and the GetProperty(\"detail\") "
          "baseline of the API tests (rule 21).")
    return 0


if __name__ == "__main__":
    sys.exit(main())
