// Risk: R-078 (gate G4 f): a Claude session cannot read a local secret file through the shell.
import assert from "node:assert/strict";
import { spawnSync } from "node:child_process";
import { readFileSync } from "node:fs";
import { fileURLToPath } from "node:url";
import test from "node:test";
import { decide, namesSecretFile } from "./secret-files-policy.mjs";

const hook = fileURLToPath(new URL("./deny-secret-files.mjs", import.meta.url));
const settings = JSON.parse(readFileSync(fileURLToPath(new URL("../settings.json", import.meta.url)), "utf8"));

const run = (stdinText) => spawnSync(process.execPath, [hook], { input: stdinText, encoding: "utf8" });
const input = (tool, command) => JSON.stringify({ tool_name: tool, tool_input: { command } });

test("commands that name a secret file are denied, in either shell", () => {
  for (const command of [
    "cat .env",
    "head -5 ./.env",
    "grep PASSWORD .env",
    "type frontend-web\\.env",
    "Get-Content .env",
    "Get-Content -Path 'C:\\Git\\HospitalManagement\\.env'",
    "cp .env /tmp/x",
    "less backend/.env.local",
    "openssl x509 -in cert.pem",
    "cat server.key",
    "set -a; . ./.env; set +a",
    "Get-Content .env,README.md",
    "Get-Content README.md,.env",
    "x=`cat .env`",
    "cat {a,.env}",
    "cat [.env]",
  ]) {
    assert.equal(namesSecretFile(command), true, command);
    for (const tool of ["Bash", "PowerShell"]) {
      const result = run(input(tool, command));
      assert.equal(result.status, 0, command);
      assert.equal(JSON.parse(result.stdout).hookSpecificOutput.permissionDecision, "deny", `${tool}: ${command}`);
    }
  }
});

test("ordinary commands and the example files pass to the permission rules", () => {
  for (const command of [
    "cp .env.example .env.example.bak",
    "cat frontend-web/.envExample",
    "git status",
    "dotnet test backend/tests/HospitalManagement.ApiTests",
    "grep -n keycloak docs/testing/README.md",
    "node --test .claude/hooks/secret-files.test.mjs",
    "jq '.key' settings.json",
    "node -e \"console.log(o.key)\"",
  ]) {
    assert.equal(namesSecretFile(command), false, command);
    const result = run(input("Bash", command));
    assert.equal(result.status, 0, command);
    assert.equal(result.stdout, "", command); // no decision: the session's own rules decide
  }
});

test("other tools are left to the permission rules", () => {
  assert.equal(decide({ tool_name: "Read", tool_input: { file_path: ".env" } }), null);
});

test("unreadable input blocks the command", () => {
  const result = run("not json");
  assert.equal(result.status, 2);
  assert.match(result.stderr, /could not check this command/);
});

test("settings.json runs the hook for Bash and PowerShell", () => {
  const entries = settings.hooks?.PreToolUse ?? [];
  const entry = entries.find((e) => e.hooks?.some((h) => h.command?.includes("deny-secret-files.mjs")));
  assert.ok(entry, "a PreToolUse entry runs deny-secret-files.mjs");
  assert.equal(entry.matcher, "Bash|PowerShell");
});

test("every Bash permission rule has a PowerShell twin", () => {
  for (const list of ["deny", "ask"]) {
    const rules = settings.permissions[list];
    const missing = rules
      .filter((r) => r.startsWith("Bash("))
      .map((r) => r.replace(/^Bash\(/, "PowerShell("))
      .filter((r) => !rules.includes(r));
    assert.deepEqual(missing, [], `${list}: PowerShell rules missing`);
  }
});
