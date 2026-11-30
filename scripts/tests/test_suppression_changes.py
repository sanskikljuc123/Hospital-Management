"""Tests for scripts/suppression_changes.py (shown to the person who merges, G8). Run: python3 -m unittest discover -s scripts/tests"""
import pathlib
import sys
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent.parent))
import suppression_changes  # noqa: E402

DIFF = """diff --git a/backend/tests/X/XTests.cs b/backend/tests/X/XTests.cs
--- a/backend/tests/X/XTests.cs
+++ b/backend/tests/X/XTests.cs
@@ -10,0 +11,3 @@
+        // Assertion rule 16 exception: the count is the contract here
+        Assert.True(n > 0, "has rows");
+    [Fact(Skip = "Known gap R-054")]
@@ -40 +43 @@
-        old line
+        [SuppressMessage("Design", "CA1001", Justification = "x")]
diff --git a/frontend-web/src/a.test.tsx b/frontend-web/src/a.test.tsx
--- a/frontend-web/src/a.test.tsx
+++ b/frontend-web/src/a.test.tsx
@@ -1,0 +2,2 @@
+// eslint-disable-next-line no-console
+it.skipIf(slow)("x #12", () => {});
diff --git a/.editorconfig b/.editorconfig
--- a/.editorconfig
+++ b/.editorconfig
@@ -5,0 +6 @@
+dotnet_diagnostic.CA2000.severity = none
diff --git a/scripts/check_assertion_rules.py b/scripts/check_assertion_rules.py
--- a/scripts/check_assertion_rules.py
+++ b/scripts/check_assertion_rules.py
@@ -1,0 +2 @@
+EXCEPTION = re.compile(r"Assertion rule (\\d+) exception:(.*)")
diff --git a/old.cs b/old.cs
deleted file mode 100644
--- a/old.cs
+++ /dev/null
@@ -1 +0,0 @@
-// Stryker disable once all : gone
"""


class SuppressionChangesTests(unittest.TestCase):
    def test_every_kind_is_found_with_its_new_line_number(self):
        self.assertEqual([(kind, path, line) for kind, path, line, _ in suppression_changes.findings(DIFF)], [
            ("assertion-rule exception", "backend/tests/X/XTests.cs", 11),
            ("skipped test", "backend/tests/X/XTests.cs", 13),
            ("analyzer suppression", "backend/tests/X/XTests.cs", 43),
            ("eslint-disable", "frontend-web/src/a.test.tsx", 2),
            ("skipped test", "frontend-web/src/a.test.tsx", 3),
            ("analyzer rule off", ".editorconfig", 6),
        ])

    def test_an_ordinary_change_lists_nothing(self):
        diff = "+++ b/backend/api/X.cs\n@@ -1 +1 @@\n-var a = 1;\n+var a = 2;\n"
        self.assertEqual(suppression_changes.findings(diff), [])


if __name__ == "__main__":
    unittest.main()
