"""Tests for scripts/check_assertion_rules.py (gate G4 g). Run: python3 -m unittest discover -s scripts/tests

Risk: R-074
"""
import pathlib
import sys
import unittest
from unittest import mock

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent.parent))
import check_assertion_rules  # noqa: E402

CS = "backend/tests/HospitalManagement.UnitTests/Sample/SampleTests.cs"
TS = "frontend-web/src/pages/Sample.test.tsx"


def cs_test(body):
    """A C# test method with the given body lines."""
    lines = ["public class SampleTests", "{", "    [Fact]", "    public async Task Sample()", "    {"]
    lines += ["        " + line for line in body.strip("\n").split("\n")]
    lines += ["    }", "}"]
    return "\n".join(lines)


def findings(text, path=CS):
    return check_assertion_rules.check({path: text})


def rules(text, path=CS):
    return [f.split(" ")[2] + " " + f.split(" ")[3].rstrip(":") for f in findings(text, path)]


class Rule15ConditionalAsserting(unittest.TestCase):
    def test_assertion_in_if_block_is_flagged(self):
        self.assertEqual(["rule 15"], rules(cs_test("if (x)\n{\n    Assert.Equal(1, y);\n}")))

    def test_assertion_in_same_line_if_is_flagged(self):
        self.assertEqual(["rule 15"], rules(cs_test("if (x) Assert.Equal(1, y);")))

    def test_assertion_in_single_statement_if_on_next_line_is_flagged(self):
        self.assertEqual(["rule 15"], rules(cs_test("if (x)\n    Assert.Equal(1, y);")))

    def test_assertion_in_else_and_switch_case_is_flagged(self):
        text = cs_test('if (x) { y = 1; } else { Assert.Equal(1, y); }\n'
                       'switch (e)\n{\n    case "401": Assert.Equal(401, s); break;\n}')
        self.assertEqual(["rule 15", "rule 15"], rules(text))

    def test_assertion_in_catch_is_flagged_but_assert_fail_is_allowed(self):
        self.assertEqual(["rule 15"], rules(cs_test("try { Act(); }\ncatch (Exception)\n{\n    Assert.Equal(1, y);\n}")))
        self.assertEqual([], rules(cs_test("try { Act(); }\ncatch (Exception ex)\n{\n    Assert.Fail(ex.Message);\n}")))

    def test_assertion_after_the_branch_is_not_flagged(self):
        self.assertEqual([], rules(cs_test("if (x)\n{\n    y = 1;\n}\nAssert.Equal(1, y);")))

    def test_if_inside_a_string_is_ignored(self):
        self.assertEqual([], rules(cs_test('var s = "if (x) {";\nAssert.Equal("a", s, "the text");')))


class Rule19Messages(unittest.TestCase):
    def test_assert_true_without_message_is_flagged(self):
        self.assertEqual(["rule 19"], rules(cs_test("Assert.True(result.Success);")))

    def test_assert_true_with_message_passes_even_across_lines_and_with_commas_inside(self):
        self.assertEqual([], rules(cs_test('Assert.True(F(a, b),\n    "must hold");')))

    def test_comma_inside_a_string_is_not_a_message(self):
        self.assertEqual(["rule 19"], rules(cs_test('Assert.False(s.Contains("a,b"));')))


class Rule12FaultedTasks(unittest.TestCase):
    def test_is_completed_alone_is_flagged(self):
        self.assertIn("rule 12", rules(cs_test('Assert.True(task.IsCompleted, "done");')))

    def test_is_completed_with_is_faulted_passes(self):
        text = cs_test('Assert.True(task.IsCompleted, "done");\nAssert.False(task.IsFaulted, "no error");')
        self.assertEqual([], rules(text))


class Rule7EmptyCollections(unittest.TestCase):
    def test_assert_all_without_proof_of_content_is_flagged(self):
        self.assertEqual(["rule 7"], rules(cs_test("Assert.All(items.EnumerateArray(), i => Assert.Equal(1, i));")))

    def test_assert_all_after_not_empty_or_contains_on_the_same_collection_passes(self):
        self.assertEqual([], rules(cs_test(
            "Assert.NotEmpty(items.EnumerateArray());\nAssert.All(items.EnumerateArray(), i => Assert.Equal(1, i));")))
        self.assertEqual([], rules(cs_test(
            "Assert.Contains(list, a => a == 1);\nAssert.All(list, a => Assert.Equal(1, a));")))

    def test_proof_on_another_collection_does_not_count(self):
        self.assertEqual(["rule 7"], rules(cs_test(
            "Assert.NotEmpty(others);\nAssert.All(items, i => Assert.Equal(1, i));")))


class Rule16Specificity(unittest.TestCase):
    def test_count_with_greater_or_equal_is_flagged(self):
        self.assertEqual(["rule 16"], rules(cs_test('Assert.True(list.Count >= 1, "some");')))

    def test_comparison_that_is_not_a_count_passes(self):
        self.assertEqual([], rules(cs_test('Assert.True(next > now, "in the future");')))

    def test_component_test_bounds_and_partial_bodies_are_flagged(self):
        text = "expect(items.length).toBeGreaterThan(0);\nexpect(onSubmit.mock.calls[0][0]).toMatchObject({ a: 1 });"
        self.assertEqual(["rule 16", "rule 16"], rules(text, TS))

    def test_to_match_object_on_something_else_passes(self):
        self.assertEqual([], rules("expect(state).toMatchObject({ a: 1 });", TS))


class Rule13NoAssertion(unittest.TestCase):
    def test_a_test_without_an_assertion_is_flagged(self):
        self.assertEqual(["rule 13"], rules(cs_test("await Service.RunAsync();")))

    def test_an_assertion_in_a_helper_counts_also_through_assert_fail(self):
        text = cs_test("await Within(Service.RunAsync());")[:-1] + (
            "    private static async Task Within(Task t)\n    {\n        try { await t; }\n        finally { }\n"
            "        Assert.Fail(\"timed out\");\n    }\n}")
        self.assertEqual([], rules(text))

    def test_a_helper_through_another_helper_counts(self):
        text = cs_test("Outer();")[:-1] + (
            "    private void Outer() => Inner();\n    private void Inner() { Assert.Equal(1, 1); }\n}")
        self.assertEqual([], rules(text))

    def test_a_component_test_each_reads_the_body_not_the_table(self):
        text = ('it.each(["a", "b"])(\n  "shows %s",\n  async (x) => {\n    render(x);\n  },\n);\n'
                'it.each(["c"])(\n  "keeps %s",\n  (x) => {\n    expect(x).toBe("c");\n  },\n);\n')
        self.assertEqual(["rule 13"], rules(text, TS))

    def test_an_exception_comment_names_rule_13(self):
        text = cs_test("// Assertion rule 13 exception: the call itself throws on a broken contract\nRun();")
        self.assertEqual([], rules(text))

    def test_an_exception_comment_does_not_reach_the_next_test(self):
        text = cs_test("// Assertion rule 13 exception: the call itself throws on a broken contract\nRun();")[:-1] + (
            "    [Fact]\n    public void Next()\n    {\n        Run();\n    }\n}")
        self.assertEqual(["rule 13"], rules(text))


class ExceptionComments(unittest.TestCase):
    def test_a_reasoned_exception_accepts_the_finding_below_it(self):
        text = cs_test("// Assertion rule 19 exception: the bool is the whole contract here\nAssert.True(ok);")
        self.assertEqual([], rules(text))

    def test_an_exception_for_another_rule_does_not_accept_it(self):
        text = cs_test("// Assertion rule 7 exception: the bool is the whole contract here\nAssert.True(ok);")
        self.assertEqual(["rule 19"], rules(text))

    def test_an_exception_without_reason_or_with_an_unknown_rule_is_a_finding(self):
        self.assertEqual(["exception comment"], rules(cs_test("// Assertion rule 3 exception:\nx = 1;\nAssert.Equal(1, x);")))
        self.assertEqual(["exception comment"],
                         rules(cs_test("// Assertion rule 22 exception: no such rule here\nx = 1;\nAssert.Equal(1, x);")))

    def test_the_exception_reaches_ten_lines_and_no_further(self):
        filler = "\n".join(["x = 1;"] * 11)
        text = cs_test("// Assertion rule 19 exception: explained once for this block\n" + filler + "\nAssert.True(ok);")
        self.assertEqual(["rule 19"], rules(text))

    def test_an_exception_covers_only_the_next_assertion(self):
        text = cs_test("// Assertion rule 19 exception: the bool is the whole contract here\nAssert.True(a);\nAssert.True(b);")
        self.assertEqual(["rule 19"], rules(text))

    def test_an_exception_inside_a_string_is_not_an_exception(self):
        text = cs_test('var s = "// Assertion rule 19 exception: not a comment at all";\nAssert.True(ok);')
        self.assertEqual(["rule 19"], rules(text))


class ReviewFindingsOfPR74(unittest.TestCase):
    """Cases qe-reviewer found in the first version of the script: misses (C3-C7) and false alarms (C8)."""

    # ---------- misses ----------
    def test_multi_line_if_condition(self):
        self.assertEqual(["rule 15"], rules(cs_test("if (a == 1\n    && b > 0)\n{\n    Assert.Equal(1, x);\n}")))

    def test_early_return_before_an_assertion(self):
        self.assertEqual(["rule 15"], rules(cs_test("if (s == 404) return;\nAssert.Equal(1, x);")))

    def test_foreach_over_a_collection_not_proven_non_empty(self):
        self.assertEqual(["rule 7"], rules(cs_test("foreach (var a in list) Assert.Equal(1, a);")))

    def test_foreach_after_proof_passes(self):
        self.assertEqual([], rules(cs_test("Assert.NotEmpty(list);\nforeach (var a in list)\n{\n    Assert.Equal(1, a);\n}")))

    def test_lower_bound_on_a_name_without_count(self):
        self.assertEqual(["rule 16"], rules(cs_test('Assert.True(recentlyFailed >= 1, "x");')))

    def test_equal_to_zero_is_no_proof_of_content(self):
        self.assertEqual(["rule 7"], rules(cs_test(
            "Assert.Equal(0, items.GetArrayLength());\nAssert.All(items.EnumerateArray(), i => Assert.Equal(1, i));")))

    def test_an_unrelated_equal_that_mentions_the_name_is_no_proof(self):
        self.assertEqual(["rule 7"], rules(cs_test(
            "Assert.Equal(HttpStatusCode.OK, response.StatusCode);\nAssert.All(response.Items, i => Assert.Equal(1, i));")))

    def test_empty_or_null_message(self):
        self.assertEqual(["rule 19", "rule 19"], rules(cs_test('Assert.True(ok, "");\nAssert.False(bad, null);')))

    def test_is_faulted_in_a_comment_does_not_count(self):
        self.assertIn("rule 12", rules(cs_test('Assert.True(stop.IsCompleted, "ended"); // IsFaulted not needed')))

    def test_partial_body_through_object_containing(self):
        self.assertEqual(["rule 16"], rules("expect(onSubmit).toHaveBeenCalledWith(expect.objectContaining({ a: 1 }));", TS))

    def test_to_match_object_on_a_body_read_further_up(self):
        text = ("const sent = onSubmit.mock.calls[0][0];\nconst x = 1;\nconst y = 2;\nconst z = 3;\n"
                "expect(sent).toMatchObject({ a: 1 });")
        self.assertEqual(["rule 16"], rules(text, TS))

    # ---------- false alarms ----------
    def test_generic_type_argument_is_not_a_comparison(self):
        self.assertEqual([], rules(cs_test('Assert.True(items.OfType<Doctor>().Count() == 2, "two doctors");')))

    def test_an_upper_bound_is_a_real_requirement(self):
        self.assertEqual([], rules(cs_test('Assert.True(token.Length <= 64, "at most 64 characters");')))

    def test_an_assertion_inside_a_comment_is_ignored(self):
        self.assertEqual([], rules(cs_test("// before: Assert.True(ok);\nx = 1;\nAssert.Equal(1, x);")))

    def test_try_finally_is_not_a_branch(self):
        self.assertEqual([], rules(cs_test("try\n{\n    Assert.Equal(1, x);\n}\nfinally\n{\n    Cleanup();\n}")))

    def test_try_with_a_catch_around_an_assertion_is_flagged(self):
        self.assertEqual(["rule 15"], rules(cs_test("try\n{\n    Assert.Equal(1, x);\n}\ncatch (Exception)\n{\n    y = 2;\n}")))

    def test_assert_all_over_a_literal_array(self):
        self.assertEqual([], rules(cs_test("Assert.All(new[] { a, b }, i => Assert.Equal(1, i));")))

    def test_verbatim_string_does_not_unbalance_the_braces(self):
        text = cs_test('var p = @"C:\\dir\\";\nif (x) { y = 1; }\nAssert.Equal(1, y);')
        self.assertEqual([], rules(text))


API = "backend/tests/HospitalManagement.ApiTests/Sample/SampleTests.cs"
E2E = "e2e/HospitalManagement.E2E/Steps/SampleSteps.cs"


class Rule21RefusalReason(unittest.TestCase):
    """A refusal asserted by its status alone passes when another check refuses with the same status."""

    def setUp(self):
        # These samples read the detail on purpose; the GetProperty("detail") baseline has its own tests (Rule21DetailRead).
        patcher = mock.patch.object(check_assertion_rules, "detail_read_findings", return_value=[])
        patcher.start()
        self.addCleanup(patcher.stop)

    def test_status_alone_is_flagged_in_an_api_test(self):
        text = cs_test("var response = await client.GetAsync(path);\nAssert.Equal(HttpStatusCode.Forbidden, response.StatusCode);")
        self.assertEqual(["rule 21"], rules(text, API))

    def test_every_way_of_writing_a_4xx_is_seen(self):
        for status in ("HttpStatusCode.Conflict", "(HttpStatusCode)expectedStatus", "(HttpStatusCode)409",
                       "StatusCodes.Status400BadRequest", "404"):
            with self.subTest(status=status):
                text = cs_test(f"var response = await client.GetAsync(path);\nAssert.Equal({status}, response.StatusCode);")
                self.assertEqual(["rule 21"], rules(text, API))

    def test_a_success_status_is_not_a_refusal(self):
        text = cs_test("var response = await client.GetAsync(path);\nAssert.Equal(HttpStatusCode.OK, response.StatusCode);")
        self.assertEqual([], rules(text, API))

    def test_the_reason_in_the_same_test_passes(self):
        for reason in ('Assert.Empty(await response.Content.ReadAsStringAsync());',
                       'Assert.Equal("x", problem.GetProperty("detail").GetString());',
                       'Assert.Equal("Bearer", Assert.Single(response.Headers.WwwAuthenticate).Scheme);',
                       'Assert.Equal(JsonValueKind.Undefined, body.ValueKind);'):
            with self.subTest(reason=reason):
                text = cs_test("var response = await client.GetAsync(path);\n"
                               f"Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);\n{reason}")
                self.assertEqual([], rules(text, API))

    def test_a_reason_helper_counts_without_an_assert_on_its_line(self):
        text = cs_test("var response = await client.GetAsync(path);\nAssert.Equal(HttpStatusCode.Forbidden, response.StatusCode);\n"
                       "await ErrorBody.AssertRefusedAsync(response, HttpStatusCode.Forbidden, \"x\");")
        self.assertEqual([], rules(text, API))

    def test_a_reason_that_is_not_asserted_does_not_count(self):
        text = cs_test("var response = await client.GetAsync(path);\nAssert.Equal(HttpStatusCode.Forbidden, response.StatusCode);\n"
                       "var body = await response.Content.ReadAsStringAsync();")
        self.assertEqual(["rule 21"], rules(text, API))

    def test_an_e2e_step_is_checked_too(self):
        text = ("public class SampleSteps\n{\n    [Then(\"it is refused\")]\n"
                "    public void Refused() => Assert.Equal(HttpStatusCode.Forbidden, _lastStatus);\n}")
        self.assertEqual(["rule 21"], rules(text, E2E))

    def test_unit_tests_are_not_checked(self):
        text = cs_test("Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);")
        self.assertEqual([], rules(text, CS))

    def test_an_exception_comment_names_rule_21(self):
        text = cs_test("var response = await client.GetAsync(path);\n"
                       "// Assertion rule 21 exception: the status is the whole contract of this probe\n"
                       "Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);")
        self.assertEqual([], rules(text, API))


class Rule5RefusedWrites(unittest.TestCase):
    def test_a_refused_write_with_nothing_read_after_it_is_flagged(self):
        text = cs_test("var response = await client.PostAsJsonAsync(path, body);\n"
                       "await ErrorBody.AssertRefusedAsync(response, HttpStatusCode.Conflict, \"x\");\n"
                       "Assert.Equal(1, x);")
        self.assertEqual(["rule 5"], rules(text, API))

    def test_the_same_through_a_plain_status_assertion(self):
        text = cs_test("var response = await client.PostAsJsonAsync(path, body);\n"
                       "Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);\n"
                       "Assert.Empty(await response.Content.ReadAsStringAsync());")
        self.assertEqual(["rule 5"], rules(text, API))

    def test_a_reason_asserted_before_the_status_does_not_count(self):
        text = cs_test("Assert.Single(body);\nvar response = await client.GetAsync(path);\n"
                       "Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);")
        self.assertEqual(["rule 21"], rules(text, API))

    def test_reading_the_state_again_passes(self):
        text = cs_test("var response = await client.DeleteAsync(path);\n"
                       "Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);\n"
                       "Assert.Empty(await response.Content.ReadAsStringAsync());\n"
                       "Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(path)).StatusCode);")
        self.assertEqual([], rules(text, API))

    def test_reading_the_body_is_not_reading_the_state(self):
        text = cs_test("var response = await client.PutAsJsonAsync(path, body);\n"
                       "Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);\n"
                       "Assert.Empty(await response.Content.ReadAsStringAsync());")
        self.assertEqual(["rule 5"], rules(text, API))

    def test_a_refused_read_after_a_write_in_the_arrange_needs_no_reread(self):
        text = cs_test("await client.PutAsJsonAsync(link, body);\n"
                       "using var refused = await person.GetAsync(path);\n"
                       "Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);\n"
                       "Assert.Empty(await refused.Content.ReadAsStringAsync());")
        self.assertEqual(["rule 18"], rules(text, API))  # the arrange write throws its status away

    def test_a_helper_that_reads_the_state_counts(self):
        text = cs_test("var response = await client.PutAsJsonAsync(path, body);\n"
                       "Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);\n"
                       "Assert.Empty(await response.Content.ReadAsStringAsync());\n"
                       "Assert.Equal(before, (await PatientAsync(admin, id)).GetRawText());")
        self.assertEqual([], rules(text, API))

    def test_a_refused_read_needs_no_reread(self):
        text = cs_test("var response = await client.GetAsync(path);\n"
                       "Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);\n"
                       "Assert.Empty(await response.Content.ReadAsStringAsync());")
        self.assertEqual([], rules(text, API))


class Rule18DiscardedStatus(unittest.TestCase):
    def test_a_status_thrown_away_is_flagged(self):
        for line in ("await api.DeleteAsync(path);", "_ = await client.PostAsync(path, null);",
                     "var (_, body) = await _admin.GetTextAsync(path);", "(_, created) = await admin.PostAsync(path, x);",
                     "if (id != 0) await api.DeleteAsync(path);"):
            with self.subTest(line=line):
                self.assertEqual(["rule 18"], rules(cs_test(line + "\nAssert.Equal(1, x);"), E2E))

    def test_a_kept_status_or_a_throwing_read_passes(self):
        for line in ("var (status, body) = await api.GetAsync(path);",
                     "var item = await client.GetFromJsonAsync<JsonElement>(path);",
                     "(await client.PostAsync(path, null)).EnsureSuccessStatusCode();",
                     "var (_, doctorId) = await _data.LinkedDoctorAsync();"):
            with self.subTest(line=line):
                self.assertEqual([], rules(cs_test(line + "\nAssert.Equal(1, x);"), API))

    def test_an_exception_comment_covers_the_call_not_the_next_assertion(self):
        text = cs_test("// Assertion rule 18 exception: clean-up of synthetic data, kept on purpose\n"
                       "foreach (var path in paths)\n    await api.DeleteAsync(path);\nAssert.Equal(1, x);")
        self.assertEqual([], rules(text, E2E))


class Rule16PartialErrorMessage(unittest.TestCase):
    def setUp(self):
        # These samples read the detail on purpose; the GetProperty("detail") baseline has its own tests (Rule21DetailRead).
        patcher = mock.patch.object(check_assertion_rules, "detail_read_findings", return_value=[])
        patcher.start()
        self.addCleanup(patcher.stop)

    def test_part_of_an_error_message_is_flagged(self):
        for line in ('Assert.Contains("not found", problem.GetProperty("detail").GetString());',
                     'Assert.Contains("Account deactivated", await response.Content.ReadAsStringAsync());',
                     'Assert.StartsWith("Doctor", problem.GetProperty("title").GetString());'):
            with self.subTest(line=line):
                self.assertEqual(["rule 16"], rules(cs_test(line), API))

    def test_an_item_in_a_list_passes(self):
        text = cs_test('Assert.Contains("Patient.Created", actions);')
        self.assertEqual([], rules(text, API))


class Report(unittest.TestCase):
    def test_a_finding_names_the_file_line_and_rule(self):
        self.assertEqual([f"G4(g) {CS}:6 rule 19: Assert.True without a message: say what was expected, "
                          "or use Equal / Single / Contains"], findings(cs_test("Assert.True(ok);")))

    def test_the_repository_files_are_found(self):
        files = list(check_assertion_rules.source_files())
        names = {p.name for p in files}
        self.assertIn("BolaTests.cs", names)
        self.assertIn("PatientForm.test.tsx", names)
        self.assertFalse(any("bin" in p.parts or "node_modules" in p.parts for p in files))



class Rule21DetailRead(unittest.TestCase):
    """R-061 (test owner P3, 2026-12-21): a new GetProperty("detail") in an API test is refused; the reads of that day are
    allowed per file, and the baseline only goes down."""
    READ = 'Assert.Equal("Gone", problem.GetProperty("detail").GetString());'
    OTHER = "backend/tests/HospitalManagement.ApiTests/Sample/OtherTests.cs"

    def setUp(self):
        self._baseline = check_assertion_rules.DETAIL_READ_BASELINE
        check_assertion_rules.DETAIL_READ_BASELINE = {API: 1}

    def tearDown(self):
        check_assertion_rules.DETAIL_READ_BASELINE = self._baseline

    def test_a_read_in_a_file_without_a_baseline_is_flagged(self):
        self.assertEqual(["rule 21"], rules(cs_test(self.READ), self.OTHER))

    def test_the_baseline_count_passes(self):
        self.assertEqual([], rules(cs_test(self.READ), API))

    def test_one_more_than_the_baseline_flags_every_read_in_the_file(self):
        self.assertEqual(["rule 21", "rule 21"], rules(cs_test(self.READ + "\n" + self.READ), API))

    def test_fewer_than_the_baseline_asks_to_lower_it(self):
        check_assertion_rules.DETAIL_READ_BASELINE = {API: 2}
        found = findings(cs_test(self.READ), API)
        self.assertEqual(1, len(found))
        self.assertIn("baseline 2: lower its entry in DETAIL_READ_BASELINE", found[0])

    def test_the_helpers_a_comment_and_a_string_are_not_reads(self):
        text = cs_test('await ErrorBody.AssertRefusedAsync(response, HttpStatusCode.NotFound, "Gone");\n'
                       '// problem.GetProperty("detail") throws when it is missing\n'
                       'var s = "problem.GetProperty(\\"detail\\")";\n'
                       'ErrorBody.AssertDetail(problem, "Gone");\nAssert.Equal(1, x);')
        self.assertEqual([], rules(text, self.OTHER))

    def test_an_excepted_read_is_not_counted(self):
        text = cs_test("// Assertion rule 21 exception: the detail is the data under test here, not a refusal\n" + self.READ)
        self.assertEqual([], rules(text, self.OTHER))

    def test_a_unit_test_is_not_checked(self):
        self.assertEqual([], rules(cs_test(self.READ), CS))

    def test_a_baseline_entry_without_its_file_is_reported(self):
        self.assertEqual([f"G4(g) {API}:1 rule 21: in DETAIL_READ_BASELINE but no such test file; remove the entry"],
                         check_assertion_rules.stale_baseline({}))

    def test_a_read_in_an_interpolated_string_is_counted(self):
        self.assertEqual(["rule 21"], rules(cs_test('var s = $"{status} {problem.GetProperty("detail").GetString()}";\nAssert.Equal(1, x);'), self.OTHER))

    def test_a_slash_pair_in_a_string_before_a_read_does_not_hide_it(self):
        self.assertEqual(["rule 21"], rules(cs_test('Assert.Equal("http://x", problem.GetProperty("detail").GetString());'), self.OTHER))

    def test_a_read_followed_by_a_comment_is_counted(self):
        self.assertEqual(["rule 21"], rules(cs_test(self.READ + " // the exact message"), self.OTHER))


if __name__ == "__main__":
    unittest.main()
