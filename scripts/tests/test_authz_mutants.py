"""Tests for scripts/authz_mutants.py (mutation of the authorization attributes). Run:
python3 -m unittest discover -s scripts/tests

Risk: R-005, R-074
"""
import pathlib
import subprocess
import sys
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent.parent))
sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
import authz_mutants  # noqa: E402
from two_step_support import PartCases, TwoStepCases  # noqa: E402

POLICIES = {"AdminOnly": {"Admin"}, "Staff": {"Admin", "Doctor", "Nurse"}, "PatientRegistration": {"Admin", "Nurse"},
            "ClinicalStaff": {"Doctor", "Nurse"}, "DoctorOnly": {"Doctor"}, "PatientOnly": {"Patient"},
            "DoctorOrPatient": {"Doctor", "Patient"}}
PATH = pathlib.Path("backend/api/Controllers/SampleController.cs")


def controller(*body, class_attribute="[Authorize]"):
    return "\n".join(["namespace Api", "{", f"    {class_attribute}", "    public class SampleController : Controller",
                      "    {"] + ["        " + line for line in body] + ["    }", "}"])


def ids(text):
    return [(index + 1, mutant_id) for index, mutant_id, _ in authz_mutants.mutants(PATH, text, POLICIES)]


class Mutants(unittest.TestCase):
    def test_a_bare_authorize_is_not_mutated_its_removal_is_equivalent(self):
        self.assertEqual([], ids(controller("public IActionResult Get() => Ok();")))

    def test_a_method_policy_is_removed_and_lets_in_each_refused_role_alone(self):
        text = controller("[HttpPut]", "[Authorize(Policy = Policies.DoctorOnly)]", "public IActionResult Put() => Ok();")
        self.assertEqual([(7, "removed"), (7, "role+:Admin"), (7, "role+:Nurse"), (7, "role+:Patient")], ids(text))

    def test_a_staff_policy_lets_in_only_the_patient(self):
        text = controller("[Authorize(Policy = Policies.Staff)]", "public IActionResult Get() => Ok();")
        self.assertEqual([(6, "removed"), (6, "role+:Patient")], ids(text))

    def test_a_method_lets_in_only_roles_its_class_lets_in_since_both_attributes_apply(self):
        text = controller("[Authorize(Policy = Policies.DoctorOnly)]", "public IActionResult Put() => Ok();",
                          class_attribute='[Authorize(Roles = Roles.Doctor + "," + Roles.Nurse + "," + Roles.Patient)]')
        self.assertEqual([(6, "removed"), (6, "role+:Nurse"), (6, "role+:Patient")],
                         [(line, mutant_id) for line, mutant_id in ids(text) if line == 6])

    def test_a_class_policy_also_limits_the_roles_a_method_mutant_lets_in(self):
        text = controller("[Authorize(Policy = Policies.DoctorOnly)]", "public IActionResult Put() => Ok();",
                          class_attribute="[Authorize(Policy = Policies.ClinicalStaff)]")
        self.assertEqual([(6, "removed"), (6, "role+:Nurse")], [(line, m) for line, m in ids(text) if line == 6])
        # The class's own policy is not limited by itself: it still lets in each role it refuses.
        self.assertEqual([(3, "removed"), (3, "role+:Admin"), (3, "role+:Patient")],
                         [(line, m) for line, m in ids(text) if line == 3])

    def test_the_mutated_text_replaces_only_that_line(self):
        text = controller("[Authorize(Policy = Policies.AdminOnly)]", "public IActionResult Get() => Ok();")
        mutated = {mutant_id: new for _, mutant_id, new in authz_mutants.mutants(PATH, text, POLICIES)}
        self.assertEqual(text.replace("        [Authorize(Policy = Policies.AdminOnly)]\n", ""), mutated["removed"])
        self.assertEqual(text.replace("Policy = Policies.AdminOnly", "Roles = global::Domain.Constants.Roles.Admin + \",\" + "
                                                                "global::Domain.Constants.Roles.Doctor"),
                         mutated["role+:Doctor"])

    def test_a_class_roles_list_loses_and_gains_each_role(self):
        text = controller("public IActionResult Get() => Ok();",
                          class_attribute='[Authorize(Roles = Roles.Doctor + "," + Roles.Nurse)]')
        self.assertEqual([(3, "removed"), (3, "role-:Doctor"), (3, "role-:Nurse"), (3, "role+:Admin"),
                          (3, "role+:Patient")], ids(text))
        mutated = {mutant_id: new for _, mutant_id, new in authz_mutants.mutants(PATH, text, POLICIES)}
        self.assertIn('    [Authorize(Roles = Roles.Doctor + "," + Roles.Nurse + "," + Roles.Admin)]', mutated["role+:Admin"])
        self.assertIn("    [Authorize(Roles = Roles.Nurse)]", mutated["role-:Doctor"])

    def test_a_class_attribute_is_found_past_other_attributes(self):
        text = "\n".join(["    [Authorize(Roles = Roles.Admin + \",\" + Roles.Doctor)]", "    [ApiController]",
                          "    // a comment", "    public sealed class X : Controller", "    {", "    }"])
        self.assertIn((1, "role+:Nurse"), ids(text))


class Accepted(unittest.TestCase):
    def test_a_reasoned_comment_above_the_attribute_accepts_that_mutant(self):
        text = controller("// Authorization mutant accepted: removed : the fallback policy admits the same four roles",
                          "[Authorize(Policy = Policies.Staff)]", "public IActionResult Get() => Ok();")
        self.assertEqual({"removed": "the fallback policy admits the same four roles"}, authz_mutants.accepted(text, 6))

    def test_a_comment_without_reason_or_not_directly_above_accepts_nothing(self):
        text = controller("// Authorization mutant accepted: removed : short", "[Authorize(Policy = Policies.Staff)]")
        self.assertEqual({}, authz_mutants.accepted(text, 6))
        text = controller("// Authorization mutant accepted: removed : a reason that is long enough", "int x;",
                          "[Authorize(Policy = Policies.Staff)]")
        self.assertEqual({}, authz_mutants.accepted(text, 7))
        self.assertEqual({"removed": "a reason that is long enough"},
                         authz_mutants.accepted(text.replace("int x;\n        ", ""), 6))  # positive control


class Stale(unittest.TestCase):
    def test_an_acceptance_that_names_no_mutant_of_its_attribute_is_stale(self):
        text = controller("// Authorization mutant accepted: role+:Doctor : the doctor is already let in here",
                          "// Authorization mutant accepted: removed : the fallback policy admits these roles",
                          "[Authorize(Policy = Policies.Staff)]", "public IActionResult Get() => Ok();")
        self.assertEqual([(7, "role+:Doctor")],
                         authz_mutants.stale_acceptances(text, authz_mutants.mutants(PATH, text, POLICIES)))


class RunTests(unittest.TestCase):
    def classify(self, returncode, stdout):
        original = authz_mutants.subprocess.run
        authz_mutants.subprocess.run = lambda *a, **k: subprocess.CompletedProcess(a, returncode, stdout, "")
        try:
            return authz_mutants.run_tests()[0]
        finally:
            authz_mutants.subprocess.run = original

    def test_killed_only_when_tests_ran_and_some_failed(self):
        self.assertEqual("killed", self.classify(1, "Failed!  - Failed:     2, Passed:   300, Skipped: 0"))

    def test_survived_only_when_every_test_passed(self):
        self.assertEqual("survived", self.classify(0, "Passed!  - Failed:     0, Passed:   302, Skipped: 0"))

    def test_a_build_error_or_no_result_is_an_error_not_a_kill(self):
        self.assertEqual("error", self.classify(1, "error CS1002: ; expected\nBuild FAILED."))
        self.assertEqual("error", self.classify(1, ""))
        self.assertEqual("error", self.classify(0, ""))


class TwoSteps(TwoStepCases, unittest.TestCase):
    script = authz_mutants
    first_step = "FullyQualifiedName~HospitalManagement.ApiTests.Security.AuthorizationMatrixTests."
    source = controller("[Authorize(Policy = Policies.PatientRegistration)]", "public IActionResult Put() => Ok();")
    mutant_ids = ("removed", "role+:Doctor", "role+:Patient")
    in_first_step = "HospitalManagement.ApiTests.Security.AuthorizationMatrixTests.Endpoint_ForEachRole"
    only_whole_suite = "HospitalManagement.ApiTests.Security.BolaTests.Patient_OtherPatient"

    def test_the_first_step_names_the_matrix_test_class(self):
        # A renamed class would leave the filter without a test, and every run would stop at the baseline.
        text = (authz_mutants.ROOT / "backend/tests/HospitalManagement.ApiTests/Security/AuthorizationMatrixTests.cs"
                ).read_text(encoding="utf-8")
        self.assertIn("namespace HospitalManagement.ApiTests.Security;", text)
        self.assertIn("public class AuthorizationMatrixTests\n", text)


class Parts(PartCases, unittest.TestCase):
    script = authz_mutants
    folder = "CONTROLLERS"
    stale_source = controller("// Authorization mutant accepted: role+:Doctor : the doctor is already let in here",
                              "[Authorize(Policy = Policies.Staff)]", "public IActionResult Get() => Ok();")
    stale_id = "role+:Doctor"
    nothing_found = "No authorization attribute found, so nothing was verified."

    def mutants_of(self, path):
        return authz_mutants.mutants(path, path.read_text(encoding="utf-8"), authz_mutants.policy_roles())


class PolicyRoles(unittest.TestCase):
    def test_the_policies_are_read_from_policies_cs(self):
        self.assertEqual(POLICIES, authz_mutants.policy_roles())


class Repository(unittest.TestCase):
    def test_every_attribute_with_arguments_in_the_controllers_has_mutants(self):
        policies = authz_mutants.policy_roles()
        for path in sorted(authz_mutants.CONTROLLERS.glob("*.cs")):
            text = path.read_text(encoding="utf-8")
            # Plain text search, not the script's own pattern: an attribute that pattern misses is caught here.
            attributes = [i for i, line in enumerate(text.split("\n"))
                          if "Authorize(" in line and not line.strip().startswith("//")]
            with self.subTest(path.name):
                self.assertEqual(sorted(set(attributes)),
                                 sorted({index for index, _, _ in authz_mutants.mutants(path, text, policies)}))


if __name__ == "__main__":
    unittest.main()
