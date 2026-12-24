/**
 * Which test each API request belongs to (R-071). A test may end while an answer is still on its way; without this,
 * the answer settles during the next test and writes to its store or shows a toast in its page. `setup.ts` starts and
 * ends the runs and connects these functions to the API client (axios) and to the mocked API (MSW).
 */
interface TestRun {
  name: string;
  ended: boolean;
}

let current: TestRun | undefined;
/** By axios config: every interceptor must return the same config object, or the answer belongs to no test. */
const startedBy = new WeakMap<object, TestRun>();
/** By MSW request ID. */
const sentBy = new Map<string, TestRun>();
let checks: { run: TestRun; problems: Promise<string[]> }[] = [];
const unattributed: string[] = [];
const never = new Promise<never>(() => {});

export function startRun(name: string) {
  current = { name, ended: false };
}

/** From here on, answers to the test's requests are dropped, and so are requests its clean-up still starts. */
export function endRun() {
  if (current) current.ended = true;
}

/** Request interceptor: remembers which test started the request. */
export function attribute<C extends object>(config: C): C {
  if (current) startedBy.set(config, current);
  return config;
}

/**
 * Delivers an answer to the test that asked for it. When that test has ended, the caller waits forever: neither an
 * answer nor an error may reach it, because both write to the store and show toasts. An answer of no known test is
 * recorded, not thrown, because the slices catch an error and turn it into a message for the user.
 */
export function settle<T>(config: { url?: string } | undefined, deliver: () => T): T | Promise<never> {
  const run = config && startedBy.get(config);
  if (!run) unattributed.push(`the answer to ${config?.url ?? "an unknown request"} belongs to no test`);
  return run?.ended ? never : deliver();
}

export function requestSent(requestId: string) {
  if (current) sentBy.set(requestId, current);
}

/** Keeps the result of a contract check with the test that sent the request, however late the check is made. */
export function addCheck(requestId: string, problems: Promise<string[]>) {
  const run = sentBy.get(requestId);
  if (run) checks.push({ run, problems });
  else unattributed.push(`mocked request ${requestId} belongs to no test`);
}

/** The problems of the current test's requests. Each problem is reported once. */
export async function takeProblems(): Promise<string[]> {
  const own = checks.filter(({ run }) => run === current);
  checks = checks.filter(({ run }) => run !== current);
  return [...(await Promise.all(own.map(({ problems }) => problems))).flat(), ...unattributed.splice(0)];
}

/** The problems of answers that arrived after their test ended, each with that test's name. */
export async function takeLateProblems(): Promise<string[]> {
  const late = checks.filter(({ run }) => run.ended);
  checks = checks.filter(({ run }) => !run.ended);
  const named = late.map(async ({ run, problems }) => (await problems).map((problem) => `${run.name}: ${problem}`));
  return [...(await Promise.all(named)).flat(), ...unattributed.splice(0)];
}
