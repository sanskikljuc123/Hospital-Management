// PreToolUse hook for Bash and PowerShell (.claude/settings.json): denies a command that names a local secret file
// (secret-files-policy.mjs; README AI rule 5). Fails closed where it can: if the input cannot be read, the policy cannot
// be loaded or the check throws, it exits 2, which blocks the tool call. It cannot block if `node` does not start; the
// permission rules in .claude/settings.json are then the only check.
import { stdin, stdout, stderr, exit } from "node:process";

try {
  const { decide } = await import("./secret-files-policy.mjs");
  const chunks = [];
  for await (const chunk of stdin) chunks.push(chunk);
  const decision = decide(JSON.parse(Buffer.concat(chunks).toString("utf8")));
  if (decision) stdout.write(JSON.stringify(decision));
} catch (error) {
  stderr.write(`Blocked: the secret-file hook could not check this command (${error.message}).\n`);
  exit(2);
}
