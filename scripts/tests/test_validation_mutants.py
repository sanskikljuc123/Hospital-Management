"""Tests for scripts/validation_mutants.py (mutation of the DTO validation attributes). Run:
python3 -m unittest discover -s scripts/tests

Risk: R-119, R-120
"""
import pathlib
import subprocess
import sys
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent.parent))
sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
import validation_mutants  # noqa: E402
from two_step_support import PartCases, TwoStepCases  # noqa: E402


def dto(*body):
    return "\n".join(["namespace Domain.Dtos", "{", "    public class SampleDto", "    {"]
                     + ["        " + line for line in body] + ["    }", "}"])


def ids(text):
    return [(index + 1, mutant_id) for index, mutant_id, _ in validation_mutants.mutants(text)]


def mutated(text):
    return {mutant_id: new for _, mutant_id, new in validation_mutants.mutants(text)}


class Mutants(unittest.TestCase):
    def test_a_range_is_removed_and_each_bound_lets_in_one_more(self):
        text = dto("[Range(5, 480)]", "public int DurationMinutes { get; set; }")
        self.assertEqual([(5, "removed:Range"), (5, "min-1:Range"), (5, "max+1:Range")], ids(text))
        self.assertIn("        [Range(4, 480)]\n", mutated(text)["min-1:Range"])
        self.assertIn("        [Range(5, 481)]\n", mutated(text)["max+1:Range"])
        self.assertEqual(text.replace("        [Range(5, 480)]\n", ""), mutated(text)["removed:Range"])

    def test_an_upper_bound_of_int_max_value_is_not_moved_there_is_no_larger_int(self):
        text = dto("[Range(1, int.MaxValue)]", "public int PatientId { get; set; }")
        self.assertEqual([(5, "removed:Range"), (5, "min-1:Range")], ids(text))
        self.assertIn("[Range(0, int.MaxValue)]", mutated(text)["min-1:Range"])

    def test_each_attribute_of_a_list_is_mutated_alone_and_the_others_stay(self):
        text = dto("[Required, MinLength(10), MaxLength(500)]", "public string Reason { get; set; } = \"\";")
        self.assertEqual([(5, "removed:Required"), (5, "removed:MinLength"), (5, "min-1:MinLength"),
                          (5, "removed:MaxLength"), (5, "max+1:MaxLength")], ids(text))
        self.assertIn("        [MinLength(10), MaxLength(500)]\n", mutated(text)["removed:Required"])
        self.assertIn("        [Required, MinLength(9), MaxLength(500)]\n", mutated(text)["min-1:MinLength"])
        self.assertIn("        [Required, MinLength(10), MaxLength(501)]\n", mutated(text)["max+1:MaxLength"])

    def test_a_constant_bound_is_moved_as_an_expression(self):
        text = dto("[MaxLength(Limits.Name)]", "public string Name { get; set; } = \"\";")
        self.assertIn("[MaxLength((Limits.Name) + 1)]", mutated(text)["max+1:MaxLength"])

    def test_a_string_length_moves_its_maximum_and_its_minimum_length(self):
        text = dto("[StringLength(50, MinimumLength = 2)]", "public string Code { get; set; } = \"\";")
        self.assertEqual([(5, "removed:StringLength"), (5, "max+1:StringLength"), (5, "min-1:StringLength")], ids(text))
        self.assertIn("[StringLength(51, MinimumLength = 2)]", mutated(text)["max+1:StringLength"])
        self.assertIn("[StringLength(50, MinimumLength = 1)]", mutated(text)["min-1:StringLength"])

    def test_a_required_with_an_error_message_is_removed_whole(self):
        text = dto('[Required(ErrorMessage = "Give a name, please")]', "public string Name { get; set; } = \"\";")
        self.assertEqual([(5, "removed:Required")], ids(text))
        self.assertNotIn("Required", mutated(text)["removed:Required"])

    def test_the_phone_line_is_left_out_with_every_attribute_on_it(self):
        text = dto("[Required(ErrorMessage = PhoneNumber.Message), E164Phone, MaxLength(PhoneNumber.MaxLength)]",
                   "public string Phone { get; set; } = \"\";", "[Required, EmailAddress]", "public string Email { get; set; } = \"\";")
        # Positive control: the email line of the same file has its mutants.
        self.assertEqual([(7, "removed:Required"), (7, "removed:EmailAddress")], ids(text))

    def test_other_attributes_and_comments_are_not_mutated(self):
        text = dto("[JsonPropertyName(\"name\")]", "// [Required]", "public string Name { get; set; } = \"\";")
        self.assertEqual([], ids(text))


class Accepted(unittest.TestCase):
    def test_a_reasoned_comment_above_the_line_accepts_that_mutant(self):
        text = dto("// Validation mutant accepted: removed:Required : the service refuses a blank name with the same 400",
                   "[Required, MaxLength(100)]", "public string Name { get; set; } = \"\";")
        self.assertEqual({"removed:Required": "the service refuses a blank name with the same 400"},
                         validation_mutants.accepted(text, 5))

    def test_a_comment_without_a_reason_accepts_nothing(self):
        text = dto("// Validation mutant accepted: removed:Required : short", "[Required]", "public string Name { get; set; }")
        self.assertEqual({}, validation_mutants.accepted(text, 5))

    def test_an_acceptance_that_names_no_mutant_of_its_line_is_stale(self):
        text = dto("// Validation mutant accepted: max+1:Range : the upper bound is int.MaxValue already",
                   "// Validation mutant accepted: removed:Range : the service refuses an unknown id with 400 too",
                   "[Range(1, int.MaxValue)]", "public int PatientId { get; set; }")
        self.assertEqual([(6, "max+1:Range")],
                         validation_mutants.stale_acceptances(text, validation_mutants.mutants(text)))


class RunTests(unittest.TestCase):
    def classify(self, returncode, stdout):
        original = validation_mutants.subprocess.run
        validation_mutants.subprocess.run = lambda *a, **k: subprocess.CompletedProcess(a, returncode, stdout, "")
        try:
            return validation_mutants.run_tests()[0]
        finally:
            validation_mutants.subprocess.run = original

    def test_killed_only_when_tests_ran_and_some_failed(self):
        self.assertEqual("killed", self.classify(1, "Failed!  - Failed:     2, Passed:   300, Skipped: 0"))

    def test_survived_only_when_every_test_passed(self):
        self.assertEqual("survived", self.classify(0, "Passed!  - Failed:     0, Passed:   302, Skipped: 0"))

    def test_a_build_error_or_no_result_is_an_error_not_a_kill(self):
        self.assertEqual("error", self.classify(1, "error CS1002: ; expected\nBuild FAILED."))
        self.assertEqual("error", self.classify(1, ""))


class TwoSteps(TwoStepCases, unittest.TestCase):
    script = validation_mutants
    first_step = "Category!=Property"
    source = dto("[Range(5, 480)]", "public int DurationMinutes { get; set; }")
    mutant_ids = ("removed:Range", "min-1:Range", "max+1:Range")
    in_first_step = "HospitalManagement.ApiTests.Security.BolaTests.Patient_OtherPatient"
    only_whole_suite = "HospitalManagement.ApiTests.PropertyBased.CareTeamPropertyTests.Property"

    def test_the_property_tests_carry_the_category_the_first_step_leaves_out(self):
        folder = validation_mutants.ROOT / "backend/tests/HospitalManagement.ApiTests/PropertyBased"
        classes = sorted(path.name for path in folder.glob("*PropertyTests.cs")
                         if '[Trait("Category", "Property")]' in path.read_text(encoding="utf-8"))
        self.assertEqual(["CareTeamPropertyTests.cs", "RecordAnswerPropertyTests.cs"], classes)

    def test_the_category_is_used_only_in_the_folder_the_script_takes_the_property_tests_from(self):
        tests = validation_mutants.ROOT / "backend/tests/HospitalManagement.ApiTests"
        folders = {str(path.parent.relative_to(tests)) for path in tests.rglob("*.cs")
                   if '[Trait("Category", "Property")]' in path.read_text(encoding="utf-8")}
        self.assertEqual({"PropertyBased"}, folders)


class Parts(PartCases, unittest.TestCase):
    script = validation_mutants
    folder = "DTOS"
    # One mutant and an acceptance of another.
    stale_source = dto("// Validation mutant accepted: max+1:Range : the upper bound is int.MaxValue already",
                       "[Range(1, int.MaxValue)]", "public int PatientId { get; set; }")
    stale_id = "max+1:Range"
    nothing_found = "No validation attribute found, so nothing was verified."

    def mutants_of(self, path):
        return validation_mutants.mutants(path.read_text(encoding="utf-8"))


class Repository(unittest.TestCase):
    def test_every_validation_attribute_line_of_the_dtos_has_mutants_or_is_the_phone_line(self):
        for path in sorted(validation_mutants.DTOS.glob("*.cs")):
            text = path.read_text(encoding="utf-8")
            # Plain text search, not the script's own pattern: an attribute line that pattern misses is caught here.
            lines = [i for i, line in enumerate(text.split("\n"))
                     if any(name + ("(" if name != "Required" and name != "EmailAddress" else "") in line
                            for name in validation_mutants.MUTATED)
                     and line.strip().startswith("[") and "E164Phone" not in line]
            with self.subTest(path.name):
                self.assertEqual(sorted(set(lines)), sorted({index for index, _, _ in validation_mutants.mutants(text)}))


if __name__ == "__main__":
    unittest.main()
