/**
 * When a patient was archived, in the user's local time as "YYYY-MM-DD HH:mm" (RISK_REGISTER Q-098).
 * The zone is the one the browser reports, passed explicitly, so the result never depends on a cached process zone.
 */
export const formatArchivedAt = (archivedAt: string): string => {
  const timeZone = Intl.DateTimeFormat().resolvedOptions().timeZone;
  const parts = new Intl.DateTimeFormat("en-GB", {
    timeZone,
    year: "numeric",
    month: "2-digit",
    day: "2-digit",
    hour: "2-digit",
    minute: "2-digit",
    hourCycle: "h23",
  }).formatToParts(new Date(archivedAt));
  const part = Object.fromEntries(parts.map(({ type, value }) => [type, value]));
  return `${part.year}-${part.month}-${part.day} ${part.hour}:${part.minute}`;
};
