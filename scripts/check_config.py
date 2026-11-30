#!/usr/bin/env python3
"""Gate G4 (k), docs/testing/QUALITY_GATES.md §1: the configuration fixes stay fixed (RISK_REGISTER level Config).

Fails when
  R-027  a client of the realm (keycloak/realms/*.json) allows the password grant (directAccessGrantsEnabled);
  R-043  the realm offers "forgot password" (resetPasswordAllowed) while no SMTP server is configured (smtpServer);
  R-029  docker-compose.yml, the file without the development override, seeds sample data or enables Swagger: it must
         set Database__SeedOnStartup and Swagger__Enabled to "false" exactly once (in map or list form), set
         ASPNETCORE_ENVIRONMENT to Production (Development turns Swagger on, Program.cs), and pass no `seeddata`;
  R-040  an image in a compose file or a Dockerfile, the gitleaks image in CI and verify.sh, or an action a workflow
         uses (`uses:`), is not pinned to a digest or a commit SHA. Not checked: the API tests' PostgreSQL container
         (Testcontainers 3.10 cannot take a digest; it uses the tag of docker-compose.yml), images the Aspire AppHost
         chooses (development only) and images a workflow names in `services:` or `container:` (none today).

Reads files only. Exit code 1 when a check fails. Usage: python3 -I scripts/check_config.py
"""
import json
import pathlib
import re
import sys

ROOT = pathlib.Path(__file__).resolve().parent.parent

IMAGE = re.compile(r"^\s*image:\s*(\S+)", re.M)
FROM = re.compile(r"^\s*FROM\s+(\S+)", re.M | re.I)
DOCKER_RUN_IMAGE = re.compile(r"\b(zricethezav/gitleaks\S*)")
USES = re.compile(r"^\s*-?\s*uses:\s*(\S+)", re.M)
DIGEST = re.compile(r"@sha256:[0-9a-f]{64}$")
COMMIT = re.compile(r"@[0-9a-f]{40}$")
SKIPPED = {"node_modules", ".claude", ".stryker-tmp", "bin", "obj", "dist", ".git"}


def realm_findings(name, realm):
    findings = [f"R-027 {name}: client `{c.get('clientId')}` allows the password grant (directAccessGrantsEnabled)"
                for c in realm.get("clients", []) if c.get("directAccessGrantsEnabled") is True]
    if realm.get("resetPasswordAllowed") is True and not realm.get("smtpServer"):
        findings.append(f"R-043 {name}: \"forgot password\" is on (resetPasswordAllowed) but no SMTP server is configured")
    return findings


def compose_findings(name, text):
    """R-029 on the compose file used without the development override."""
    findings = []
    for setting, wanted in (("Database__SeedOnStartup", "false"), ("Swagger__Enabled", "false"),
                            ("ASPNETCORE_ENVIRONMENT", "Production")):
        values = re.findall(rf"^\s*(?:-\s*)?{setting}\s*[:=]\s*\"?(\w+)\"?\s*$", text, re.M)
        if values != [wanted]:
            findings.append(f"R-029 {name}: `{setting}` must be set once, to \"{wanted}\" (found: {values or 'not set'})")
    if re.search(r"\bseeddata\b", text, re.I):
        findings.append(f"R-029 {name}: passes `seeddata`, which seeds sample data at start-up (Program.cs)")
    return findings


def image_findings(name, references, pinned=DIGEST):
    return [f"R-040 {name}: `{ref}` is not pinned to a digest" if pinned is DIGEST
            else f"R-040 {name}: `{ref}` is not pinned to a commit SHA"
            for ref in references if not pinned.search(ref) and not ref.startswith("./")]


def check(root=ROOT):
    findings = []
    realms = sorted((root / "keycloak" / "realms").glob("*.json"))
    if not realms:
        findings.append("R-027 keycloak/realms/: no realm file found, so nothing was checked")
    for path in realms:
        findings += realm_findings(path.relative_to(root).as_posix(), json.loads(path.read_text(encoding="utf-8")))
    compose = root / "docker-compose.yml"
    findings += compose_findings("docker-compose.yml", compose.read_text(encoding="utf-8"))
    for path in sorted(root.glob("docker-compose*.yml")) + sorted(root.glob("*/docker-compose*.yml")):
        findings += image_findings(path.relative_to(root).as_posix(), IMAGE.findall(path.read_text(encoding="utf-8")))
    for path in sorted(root.rglob("Dockerfile")):
        if SKIPPED.intersection(path.relative_to(root).parts):
            continue  # build output and tool sandboxes (git-ignored), and the Claude worktrees
        refs = [r for r in FROM.findall(path.read_text(encoding="utf-8")) if r.lower() != "scratch"]
        findings += image_findings(path.relative_to(root).as_posix(), refs)
    for path in sorted((root / ".github" / "workflows").glob("*.yml")) + [root / "scripts" / "verify.sh"]:
        text = path.read_text(encoding="utf-8")
        name = path.relative_to(root).as_posix()
        findings += image_findings(name, DOCKER_RUN_IMAGE.findall(text))
        findings += image_findings(name, USES.findall(text), pinned=COMMIT)
    return findings


def main():
    findings = check()
    if findings:
        print("G4 (k) failed: a configuration fix is undone (RISK_REGISTER level Config):")
        print("\n".join(f"  {f}" for f in findings))
        return 1
    print("G4 (k) passed: password grant off, password reset off without SMTP, docker-compose.yml in Production without "
          "sample data or Swagger, images (compose, Dockerfiles, gitleaks) and actions pinned.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
