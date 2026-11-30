// Which shell commands may not touch the local secret files (docs/testing/README.md, AI rule 5). The permission rules in
// .claude/settings.json deny the Read and Edit tools on them, but a shell can read a file in many ways (cat, head,
// type, Get-Content, grep, copy), so the PreToolUse hook deny-secret-files.mjs denies any Bash or PowerShell command
// that names one. Pure functions only, so the tests can import them without running the hook.

// .env and .env.local anywhere (also frontend-web/.env, in a list `a,.env`, a brace or a backtick), but not .env.example
// or .envExample; a key or certificate file has a name before its extension (server.key), so `jq '.key'` passes.
const before = "(?:^|[\\s\"'=/\\\\:;|&<>(),`{}\\[\\]])";
const after = "(?=$|[\\s\"';|&<>)*?,`{}\\[\\]])";
// After a key or certificate extension a ')' is left out: `o.key)` is a property in code far more often than a file.
const afterKey = "(?=$|[\\s\"';|&<>*?,`{}\\[\\]])";
const secretFile = new RegExp(`${before}\\.env(?:\\.local)?${after}|[\\w-]\\.(?:pfx|pem|key)${afterKey}`, "i");

/** True when the command names a secret file the session must not read or change. */
export function namesSecretFile(command) {
  return typeof command === "string" && secretFile.test(command);
}

/**
 * The hook's answer for one PreToolUse input: `null` hands the command on to the session's own permission rules (the
 * hook only denies, it never approves), otherwise a deny decision. Only Bash and PowerShell are checked; the Read and
 * Edit tools are covered by the permission rules.
 */
export function decide(input) {
  const tool = input?.tool_name;
  if (tool !== "Bash" && tool !== "PowerShell") return null;
  return namesSecretFile(input?.tool_input?.command)
    ? {
        hookSpecificOutput: {
          hookEventName: "PreToolUse",
          permissionDecision: "deny",
          permissionDecisionReason:
            "This command names a local secret file (.env, .env.local, *.pfx, *.pem, *.key); README AI rule 5 keeps them out of Claude sessions.",
        },
      }
    : null;
}
