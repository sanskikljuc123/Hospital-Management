#!/usr/bin/env python3
"""Was exactly this content already mutation-tested in its pull request? (docs/testing/TEST_STRATEGY.md §11, Q-222, R-079)

A pull request's mutation run (G9) tests the merge of the pull request into `master`. When `master` has not moved since,
the merge commit holds the same files and changes the same lines, so a second run after the merge finds nothing new. A
passed run leaves an artifact named `mutation-passed-<tree>-<base>`: the tree is every file of the tested merge commit,
the base the commit it was compared with. This script looks for that artifact and prints the address of its run, or
nothing.

Nothing means: mutate as usual. So it is printed whenever something is missing, unclear or GitHub does not answer; the
reason goes to the error output. The run counts only when it is a successful `pull_request` run of mutation.yml, of a
branch of this repository (a fork could upload an artifact with any name), for the commit that was merged.

Usage (mutation.yml, on a push to master; needs GH_TOKEN and GITHUB_REPOSITORY):
  python3 -I scripts/checked_content.py mutation-passed-<tree>-<base> <merged head commit>
"""
import json
import os
import subprocess
import sys

WORKFLOW = ".github/workflows/mutation.yml"


def api(path):
    """The JSON answer of GitHub, through `gh`, which the runner has."""
    result = subprocess.run(["gh", "api", f"repos/{os.environ['GITHUB_REPOSITORY']}/{path}"], capture_output=True,
                            encoding="utf-8", timeout=60, check=True)
    return json.loads(result.stdout)


def checked_in(name, head):
    """The address of the run that passed on this content, or None."""
    for artifact in api(f"actions/artifacts?name={name}&per_page=100")["artifacts"]:
        source = artifact["workflow_run"]
        if (artifact["name"] != name or source["head_sha"] != head
                or source["head_repository_id"] != source["repository_id"]):
            continue
        run = api(f"actions/runs/{source['id']}")
        if (run["event"], run["path"], run["conclusion"]) == ("pull_request", WORKFLOW, "success"):
            return run["html_url"]
    return None


def main(argv):
    name, head = argv
    if not head:
        print("Not a merge commit: the changed code is mutated.", file=sys.stderr)
        return 0
    try:
        found = checked_in(name, head)
    except (subprocess.SubprocessError, OSError, ValueError, KeyError, TypeError) as error:
        print(f"GitHub gave no usable answer ({type(error).__name__}): the changed code is mutated.", file=sys.stderr)
        return 0
    if found:
        print(found)
    else:
        print(f"No passed run of a pull request for {name}: the changed code is mutated.", file=sys.stderr)
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
