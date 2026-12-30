/**
 * Appointment times in the user's own time zone (RISK_REGISTER R-060, Q-102, Q-103). The zone is the one the browser
 * reports, passed explicitly to Intl, so the result never depends on the process zone or on dayjs.
 */
export const browserTimeZone = (): string => Intl.DateTimeFormat().resolvedOptions().timeZone;

type Wall = { year: number; month: number; day: number; hour: number; minute: number; second: number };

const wallClock = (instant: number, timeZone: string): Wall => {
  const parts = new Intl.DateTimeFormat("en-GB", {
    timeZone,
    year: "numeric",
    month: "2-digit",
    day: "2-digit",
    hour: "2-digit",
    minute: "2-digit",
    second: "2-digit",
    hourCycle: "h23",
  }).formatToParts(new Date(instant));
  const part = Object.fromEntries(parts.map(({ type, value }) => [type, Number(value)]));
  return {
    year: part.year,
    month: part.month,
    day: part.day,
    hour: part.hour,
    minute: part.minute,
    second: part.second,
  };
};

const pad = (value: number) => String(value).padStart(2, "0");

/** The zone's offset from UTC at an instant, in minutes (e.g. 60 for 09:00 in Sarajevo in winter). */
const offsetMinutes = (instant: number, timeZone: string): number => {
  const wall = wallClock(instant, timeZone);
  const asUtc = Date.UTC(wall.year, wall.month - 1, wall.day, wall.hour, wall.minute, wall.second);
  return Math.round((asUtc - Math.floor(instant / 1000) * 1000) / 60_000);
};

const formatOffset = (minutes: number): string => {
  const sign = minutes < 0 ? "-" : "+";
  const absolute = Math.abs(minutes);
  return `${sign}${pad(Math.floor(absolute / 60))}:${pad(absolute % 60)}`;
};

/** An API time as the user reads it: "YYYY-MM-DD HH:mm" in their zone. */
export const formatLocal = (scheduledAt: string): string => {
  const { date, time } = localParts(scheduledAt);
  return `${date} ${time}`;
};

/** An API time split into the local "YYYY-MM-DD" and "HH:mm" a form shows. */
export const localParts = (scheduledAt: string): { date: string; time: string } => {
  const wall = wallClock(Date.parse(scheduledAt), browserTimeZone());
  return { date: `${wall.year}-${pad(wall.month)}-${pad(wall.day)}`, time: `${pad(wall.hour)}:${pad(wall.minute)}` };
};

/**
 * A local date and time as the API takes it: the same wall-clock time with that day's offset, e.g.
 * "2027-03-29T09:00:00+02:00". The offset is the one of the chosen moment, not of today (daylight saving, R-060).
 */
export const withOffset = (date: string, time: string): string => {
  const [year, month, day] = date.split("-").map(Number);
  const [hour, minute, second = 0, millisecond = 0] = time.split(/[:.]/).map(Number);
  const wallAsUtc = Date.UTC(year, month - 1, day, hour, minute, second, millisecond);
  const timeZone = browserTimeZone();
  // The offset at the instant first guessed, then at the instant that guess gives: right on both sides of a change.
  const firstGuess = offsetMinutes(wallAsUtc, timeZone);
  const offset = offsetMinutes(wallAsUtc - firstGuess * 60_000, timeZone);
  const fraction = millisecond ? `.${String(millisecond).padStart(3, "0")}` : "";
  return `${date}T${pad(hour)}:${pad(minute)}:${pad(second)}${fraction}${formatOffset(offset)}`;
};

/** The first moment of a local day, for the "From" filter. */
export const startOfDay = (date: string): string => withOffset(date, "00:00");

/** The last moment of a local day, for the "To" filter: the API's `to` is inclusive (Q-103 2). */
export const endOfDay = (date: string): string => withOffset(date, "23:59:59.999");

/** Today's local date, "YYYY-MM-DD". */
export const today = (): string => localParts(new Date().toISOString()).date;

/** The last moment of yesterday in the user's zone: a visit up to here started before today 00:00 (R-050). */
export const endOfYesterday = (): string => {
  const [year, month, day] = today().split("-").map(Number);
  return endOfDay(new Date(Date.UTC(year, month - 1, day - 1)).toISOString().slice(0, 10));
};
