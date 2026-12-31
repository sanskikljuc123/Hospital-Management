"""After a merge the changed code is mutated again unless its pull request passed with exactly this content; any doubt
means that it is (Q-222). Run: python3 -I -m unittest discover -s scripts/tests

Risk: R-074, R-079

`gh` never runs: subprocess.run answers with the JSON that GitHub's API gives.
"""
import contextlib
import copy
import io
import json
import os
import pathlib
import subprocess
import sys
import unittest
from unittest import mock

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[1]))
import checked_content  # noqa: E402

NAME, HEAD, URL = "mutation-passed-t1-b1", "c0ffee", "https://github.com/o/r/actions/runs/7"
ARTIFACT = {"name": NAME, "workflow_run": {"id": 7, "repository_id": 1, "head_repository_id": 1, "head_sha": HEAD}}
RUN = {"event": "pull_request", "path": ".github/workflows/mutation.yml", "conclusion": "success", "html_url": URL}


def changed(source, **values):
    result = copy.deepcopy(source)
    for key, value in values.items():
        (result if key in result else result["workflow_run"])[key] = value
    return result


class CheckedContentTests(unittest.TestCase):
    def ask(self, artifacts=(ARTIFACT,), run=RUN, head=HEAD, failure=None):
        """(exit code, printed address, reason, API paths asked for)"""
        asked = []

        def gh(command, **_):
            asked.append(command[2])
            if failure:
                raise failure
            answer = {"artifacts": list(artifacts)} if "/artifacts?" in command[2] else run
            return subprocess.CompletedProcess(command, 0, answer if isinstance(answer, str) else json.dumps(answer), "")

        out, err = io.StringIO(), io.StringIO()
        with mock.patch.object(checked_content.subprocess, "run", gh), contextlib.redirect_stdout(out), \
                contextlib.redirect_stderr(err), mock.patch.dict(os.environ, {"GITHUB_REPOSITORY": "o/r"}):
            code = checked_content.main([NAME, head])
        return code, out.getvalue(), err.getvalue(), asked

    def test_the_passed_run_of_the_merged_pull_request_is_named(self):
        code, out, _, asked = self.ask()
        self.assertEqual((0, URL + "\n"), (code, out))
        self.assertEqual([f"repos/o/r/actions/artifacts?name={NAME}&per_page=100", "repos/o/r/actions/runs/7"], asked)

    def test_any_other_run_does_not_count(self):
        cases = {
            "no artifact": {"artifacts": ()},
            "another content": {"artifacts": (changed(ARTIFACT, name="mutation-passed-t2-b1"),)},
            "another head": {"artifacts": (changed(ARTIFACT, head_sha="beef"),)},
            "a fork": {"artifacts": (changed(ARTIFACT, head_repository_id=2),)},
            "a push": {"run": changed(RUN, event="push")},
            "another workflow": {"run": changed(RUN, path=".github/workflows/ci.yml")},
            "a failed run": {"run": changed(RUN, conclusion="failure")},
            "a run not finished": {"run": changed(RUN, conclusion=None)},
        }
        for name, values in cases.items():
            with self.subTest(name):
                code, out, err, _ = self.ask(**values)
                self.assertEqual((0, ""), (code, out))
                self.assertIn(f"No passed run of a pull request for {NAME}", err)

    def test_a_later_artifact_counts_when_the_first_does_not(self):
        self.assertEqual(URL + "\n", self.ask(artifacts=(changed(ARTIFACT, head_sha="beef"), ARTIFACT))[1])

    def test_no_answer_or_an_unusable_one_means_mutate(self):
        for name, values in {"gh fails": {"failure": subprocess.CalledProcessError(1, "gh")},
                             "too slow": {"failure": subprocess.TimeoutExpired("gh", 60)},
                             "no gh": {"failure": FileNotFoundError("gh")},
                             "not JSON": {"run": "<html>"}, "another shape": {"run": {}}}.items():
            with self.subTest(name):
                code, out, err, _ = self.ask(**values)
                self.assertEqual((0, ""), (code, out))
                self.assertIn("GitHub gave no usable answer", err)

    def test_a_commit_that_is_no_merge_asks_nothing(self):
        code, out, err, asked = self.ask(head="")
        self.assertEqual((0, "", []), (code, out, asked))
        self.assertIn("Not a merge commit", err)


if __name__ == "__main__":
    unittest.main()
