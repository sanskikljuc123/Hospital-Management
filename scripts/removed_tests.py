"""Lists every test a pull request removes, and every test that keeps its name but loses data rows, for the person who
merges (QUALITY_GATES §2, G8; R-080, Q-145).

Usage: python3 -I scripts/removed_tests.py <base commit>

A test is removed when its name exists at the base commit and nowhere in the working tree, so a test moved to another
file is not listed. A renamed test is listed as removed, with the tests the pull request adds next to it, so a person
sees whether it was renamed. Three kinds are read:

- C#: a method with `[Fact` or `[Theory` in `backend/tests/` and `e2e/`, named `Class.Method`; its cases are its
  `[InlineData` rows (a `[MemberData]` or `[ClassData]` test counts as one case).
- Gherkin: a `Scenario` or `Scenario Outline` in `e2e/**/*.feature`, named `Feature › Scenario`; the cases of an
  outline are the rows of its `Examples` tables, without the header rows.
- Component: an `it(` or `test(` title in `frontend-web/src/**/*.test.ts(x)`, with any modifier (`.skip`, `.each` …);
  the cases of `.each` are the entries of its array, or the rows of its template table without the header.

Rows are summed over every file that holds the name, so moving a test does not count as fewer cases, and removing one
of two tests with the same name shows as a case lost. Known limits: the counts are read from the source, so a `.each` table
built at run time counts as one case and the totals can be lower than the test runner's; a C# test is found by its attribute at the start of a line, so a commented-out `// [Fact]` is not a test; a regex
literal is recognised by the character before it, so an unusual one can hide the component tests after it in its file.

It never fails the build. When either side cannot be read it says so, never "No test removed". Exit code 0 unless the
arguments are wrong.
"""
import re
import subprocess
import sys
from collections import Counter
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
KINDS = ("C#", "Gherkin", "Component")

CSHARP_ATTRIBUTE = re.compile(r"^\s*\[\s*(?:Fact|Theory)\b")
INLINE_DATA = re.compile(r"^\s*\[\s*InlineData\b")
METHOD = re.compile(r"^\s*(?:public|internal|private|protected)\b[^=;(]*?\b(\w+)\s*\(")
CLASS = re.compile(r"^\s*(?:(?:public|internal|private|protected|sealed|static|abstract|partial|file)\s+)*class\s+(\w+)")
FEATURE = re.compile(r"^\s*Feature:\s*(.*?)\s*$")
SCENARIO = re.compile(r"^\s*(Scenario Outline|Scenario Template|Scenario|Example):\s*(.*?)\s*$")
EXAMPLES = re.compile(r"^\s*(?:Examples|Scenarios):")
MODIFIERS = {"skip", "only", "todo", "each", "skipIf", "runIf", "concurrent", "sequential", "fails"}


def kind_of(path):
    if path.endswith(".cs") and path.startswith(("backend/tests/", "e2e/")):
        return "C#"
    if path.endswith(".feature") and path.startswith("e2e/"):
        return "Gherkin"
    if path.startswith("frontend-web/src/") and re.search(r"\.test\.tsx?$", path):
        return "Component"
    return None


def csharp_tests(text):
    """[(Class.Method, cases)] of the [Fact] and [Theory] methods."""
    tests, in_test, rows, cls = [], False, 0, ""
    for line in text.splitlines():
        found_class = CLASS.match(line)
        if found_class and not in_test:
            cls = found_class.group(1)
        if CSHARP_ATTRIBUTE.match(line):
            in_test, rows = True, 0
        elif in_test and INLINE_DATA.match(line):
            rows += 1
        elif in_test and METHOD.match(line):
            tests.append((f"{cls}.{METHOD.match(line).group(1)}", max(rows, 1)))
            in_test = False
    return tests


def gherkin_tests(text):
    """[(Feature › Scenario, cases)]; an outline's cases are its Examples rows without the header rows."""
    tests, feature, current, in_examples, header_seen = [], "", None, False, False
    for line in text.splitlines():
        if FEATURE.match(line):
            feature = FEATURE.match(line).group(1)
        elif SCENARIO.match(line):
            keyword, name = SCENARIO.match(line).groups()
            current = [f"{feature} › {name}", 0 if keyword in ("Scenario Outline", "Scenario Template") else 1]
            tests.append(current)
            in_examples = False
        elif EXAMPLES.match(line):
            in_examples, header_seen = True, False
        elif in_examples and current and line.strip().startswith("|"):
            if header_seen:
                current[1] += 1
            header_seen = True
        elif in_examples and line.strip() and not line.strip().startswith(("#", "@")):
            in_examples = False
    return [(name, max(cases, 1)) for name, cases in tests]


def skip_string(text, i):
    """Index just after the string literal that starts at text[i]."""
    quote, i = text[i], i + 1
    while i < len(text):
        if text[i] == "\\":
            i += 2
            continue
        if text[i] == quote:
            return i + 1
        if quote == "`" and text.startswith("${", i):
            i = skip_balanced(text, i + 1)
            continue
        i += 1
    return i


def skip_comment(text, i):
    """Index just after the comment that starts at text[i], or i when none starts there."""
    if text.startswith("//", i):
        end = text.find("\n", i)
        return len(text) if end < 0 else end
    if text.startswith("/*", i):
        end = text.find("*/", i + 2)
        return len(text) if end < 0 else end + 2
    return i


def regex_end(text, i):
    """Index just after a regex literal starting at text[i] ("/" where an expression starts), or i when none does."""
    if text[i] != "/" or text.startswith(("//", "/*"), i):
        return i
    before = text[:i].rstrip()
    if before and before[-1] not in "(,=:[!&|?{};+-*%<>~^" and not before.endswith("return"):
        return i
    j, in_class = i + 1, False
    while j < len(text) and text[j] != "\n":
        if text[j] == "\\":
            j += 2
            continue
        if text[j] == "[":
            in_class = True
        elif text[j] == "]":
            in_class = False
        elif text[j] == "/" and not in_class:
            return j + 1
        j += 1
    return i


def skip_balanced(text, i):
    """Index just after the bracket that closes the one at text[i] ( ( [ { < ), skipping strings and comments."""
    pairs = {"(": ")", "[": "]", "{": "}", "<": ">"}
    stack = [pairs[text[i]]]
    i += 1
    while i < len(text) and stack:
        after_comment = skip_comment(text, i)
        if after_comment == i:
            after_comment = regex_end(text, i)
        if after_comment != i:
            i = after_comment
            continue
        char = text[i]
        if char in "'\"`" and stack[-1] != ">":
            i = skip_string(text, i)
            continue
        if char == stack[-1]:
            stack.pop()
        elif char in "([{" or (char == "<" and stack[-1] == ">"):
            stack.append(pairs[char])
        elif char == ">" and text[i - 1] == "=":
            pass  # an arrow inside a type, not a closing bracket
        i += 1
    return i


def count_entries(text, start, end):
    """Top-level entries of the array text[start:end] (between its brackets)."""
    entries, content, i = 0, False, start
    while i < end:
        after_comment = skip_comment(text, i)
        if after_comment == i:
            after_comment = regex_end(text, i)
        if after_comment != i:
            i = after_comment
            continue
        char = text[i]
        if char in "'\"`":
            content, i = True, skip_string(text, i)
            continue
        if char in "([{":
            content, i = True, skip_balanced(text, i)
            continue
        if char == ",":
            entries, content = entries + (1 if content else 0), False
        elif not char.isspace():
            content = True
        i += 1
    return entries + (1 if content else 0)


def table_rows(literal):
    """Rows of an it.each template table, without the header row."""
    rows = [line for line in literal.strip("`").splitlines() if line.strip()]
    return max(len(rows) - 1, 0)


def component_tests(text):
    """[(title, cases)] of the it( and test( calls, with their modifiers."""
    tests, i = [], 0
    while i < len(text):
        after_comment = skip_comment(text, i)
        if after_comment == i:
            after_comment = regex_end(text, i)
        if after_comment != i:
            i = after_comment
            continue
        if text[i] in "'\"`":
            i = skip_string(text, i)
            continue
        match = re.compile(r"\b(?:it|test)\b").match(text, i)
        if not match or (i > 0 and (text[i - 1] in "._$" or text[i - 1].isalnum())):
            i += 1
            continue
        found = component_call(text, match.end())
        if found:
            tests.append(found[:2])
            i = found[2]
        else:
            i = match.end()
    return tests


def each_cases(text, i):
    """Entries of the .each table at text[i:]: an array literal, or a const array of the same file named there."""
    array = re.compile(r"\s*\[").match(text, i)
    if not array:
        name = re.compile(r"\s*(\w+)\s*\)").match(text, i)
        declared = name and re.compile(r"\b(?:const|let)\s+" + name.group(1) + r"\b\s*(?::[^=]*)?=\s*\[").search(text)
        if not declared:
            return 1  # a table built at run time: one case, as the rows cannot be read
        array = declared
    return count_entries(text, array.end(), skip_balanced(text, array.end() - 1) - 1)


def component_call(text, i):
    """(title, cases, end) when text[i:] continues an it/test call with a string title, else None."""
    cases = 1
    while True:
        modifier = re.compile(r"\s*\.\s*(\w+)").match(text, i)
        if not modifier or modifier.group(1) not in MODIFIERS:
            break
        i = modifier.end()
        name = modifier.group(1)
        generic = re.compile(r"\s*<").match(text, i)
        if generic:
            i = skip_balanced(text, generic.end() - 1)
        if name == "each":
            table = re.compile(r"\s*([(`])").match(text, i)
            if not table:
                return None
            start = table.end() - 1
            if table.group(1) == "`":
                end = skip_string(text, start)
                cases = table_rows(text[start:end])
                i = end
            else:
                end = skip_balanced(text, start)
                cases = each_cases(text, start + 1)
                i = end
        elif name in ("skipIf", "runIf"):
            call = re.compile(r"\s*\(").match(text, i)
            if call:
                i = skip_balanced(text, call.end() - 1)
    title = re.compile(r"\s*\(\s*(['\"`])").match(text, i)
    if not title:
        return None
    start = title.end() - 1
    end = skip_string(text, start)
    return text[start + 1:end - 1], max(cases, 1), end


PARSERS = {"C#": csharp_tests, "Gherkin": gherkin_tests, "Component": component_tests}


def collect(files):
    """{kind: Counter(name -> cases)} and {kind: Counter(name -> occurrences)} over {path: text}."""
    cases = {kind: Counter() for kind in KINDS}
    counts = {kind: Counter() for kind in KINDS}
    for path, text in files.items():
        kind = kind_of(path)
        if not kind:
            continue
        for name, rows in PARSERS[kind](text):
            cases[kind][name] += rows
            counts[kind][name] += 1
    return cases, counts


def compare(base_files, head_files):
    """(totals, removed, added, fewer): totals [(kind, tests before, after, cases before, after)]; removed and added
    [(kind, name)];
    fewer [(kind, name, cases before, cases after)] for tests at both sides with fewer cases."""
    base_cases, base_counts = collect(base_files)
    head_cases, head_counts = collect(head_files)
    totals, removed, added, fewer = [], [], [], []
    for kind in KINDS:
        totals.append((kind, sum(base_counts[kind].values()), sum(head_counts[kind].values()),
                       sum(base_cases[kind].values()), sum(head_cases[kind].values())))
        removed += [(kind, name) for name in sorted(base_cases[kind]) if name not in head_cases[kind]]
        added += [(kind, name) for name in sorted(head_cases[kind]) if name not in base_cases[kind]]
        fewer += [(kind, name, base_cases[kind][name], head_cases[kind][name]) for name in sorted(base_cases[kind])
                  if name in head_cases[kind] and head_cases[kind][name] < base_cases[kind][name]]
    return totals, removed, added, fewer


def render(totals, removed, added, fewer):
    lines = ["### Tests removed in this pull request", "",
             "| Kind | Tests before | Tests after | Cases before | Cases after |", "|---|---|---|---|---|"]
    lines += [f"| {kind} | {before} | {after} | {cases_before} | {cases_after} |"
              for kind, before, after, cases_before, cases_after in totals]
    lines.append("")
    if not removed and not fewer:
        lines.append("No test removed and no test lost a case: every C# test, Gherkin scenario and component test of "
                     "the base commit still exists with at least as many cases.")
        return "\n".join(lines)
    lines.append("The person who merges checks that each one is meant (the PR template's \"removed, skipped or "
                 "loosened?\"). A moved test is not listed.")
    if removed:
        lines += ["", "| Kind | Removed test |", "|---|---|"]
        lines += [f"| {kind} | {cell(name)} |" for kind, name in removed]
    if removed and added:
        lines += ["", "Tests this pull request adds (a removed test may have been renamed to one of these):", "",
                  "| Kind | Added test |", "|---|---|"]
        lines += [f"| {kind} | {cell(name)} |" for kind, name in added]
    if fewer:
        lines += ["", "| Kind | Test with fewer cases | Cases before | Cases after |", "|---|---|---|---|"]
        lines += [f"| {kind} | {cell(name)} | {before} | {after} |" for kind, name, before, after in fewer]
    return "\n".join(lines)


def cell(name):
    return name.replace("|", "\\|").replace("\n", " ")


def git(*args):
    result = subprocess.run(["git", *args], cwd=ROOT, capture_output=True)
    if result.returncode != 0:
        raise RuntimeError(f"git {args[0]} failed: {result.stderr.decode('utf-8', 'replace').strip()[:200]}")
    return result.stdout


def base_files(base):
    paths = git("ls-tree", "-r", "-z", "--name-only", base).decode("utf-8").split("\0")
    return {path: git("show", f"{base}:{path}").decode("utf-8") for path in paths if path and kind_of(path)}


def head_files():
    paths = git("ls-files", "-z").decode("utf-8").split("\0")
    return {path: (ROOT / path).read_text(encoding="utf-8") for path in paths
            if path and kind_of(path) and (ROOT / path).is_file()}


def main():
    if len(sys.argv) != 2:
        print(__doc__.strip().splitlines()[3], file=sys.stderr)
        return 2
    sys.stdout.reconfigure(encoding="utf-8")
    try:
        before, after = base_files(sys.argv[1]), head_files()
    except (RuntimeError, UnicodeDecodeError, OSError) as error:
        print("### Tests removed in this pull request")
        print()
        print(f"Could not compare with `{sys.argv[1]}`, so removed tests could not be listed: {error}. "
              "Check the diff for removed tests by hand.")
        return 0
    print(render(*compare(before, after)))
    return 0


if __name__ == "__main__":
    sys.exit(main())
