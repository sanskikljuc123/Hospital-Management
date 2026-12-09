import { ReactElement, ReactNode } from "react";
import { Provider } from "react-redux";
import { ConfigProvider } from "antd";
import { render } from "@testing-library/react";
import { vi } from "vitest";
import userEvent from "@testing-library/user-event";
import { store } from "../store/store";

/**
 * Renders a component the way the app does: inside the Redux store the pages and forms dispatch to directly.
 * antd's animations are off, so a drawer that closes is gone at once instead of after an animation whose length
 * depends on how busy the machine is (no waiting on timing, TEST_STRATEGY §8).
 * Returns a user-event instance for realistic typing and clicking; `rerender` keeps the same providers.
 */
export function renderWithStore(ui: ReactElement) {
  return { user: userEvent.setup(), ...render(ui, { wrapper: AppProviders }) };
}

/** A wrapper, not part of the rendered element, so `rerender` keeps the store and the theme. */
function AppProviders({ children }: { children: ReactNode }) {
  return (
    <ConfigProvider theme={{ token: { motion: false } }}>
      <Provider store={store}>{children}</Provider>
    </ConfigProvider>
  );
}

/** Runs `body` with the process in another time zone, as the browser of a user in that zone would be. */
export async function inTimeZone(timeZone: string, body: () => Promise<void>) {
  const previous = process.env.TZ;
  process.env.TZ = timeZone;
  try {
    await body();
  } finally {
    process.env.TZ = previous;
  }
}

/**
 * Runs `body` as a browser that reports `timeZone` as the user's zone (Intl.DateTimeFormat().resolvedOptions()).
 * Unlike `inTimeZone`, it also works in a worker thread, where a changed TZ is not picked up (StrykerJS runs there).
 * It affects only code that reads the zone from `resolvedOptions()`, not `Date`'s local methods or dayjs.
 */
export async function inBrowserTimeZone(timeZone: string, body: () => Promise<void>) {
  const resolvedOptions = Intl.DateTimeFormat.prototype.resolvedOptions;
  const spy = vi.spyOn(Intl.DateTimeFormat.prototype, "resolvedOptions").mockImplementation(function (
    this: Intl.DateTimeFormat,
  ) {
    return { ...resolvedOptions.call(this), timeZone };
  });
  try {
    await body();
  } finally {
    spy.mockRestore();
  }
}

/** The field errors on screen, joined, for a failure message only: which rule refused the save (rule 21). antd ErrorList. */
export const fieldErrors = () =>
  Array.from(document.querySelectorAll(".ant-form-item-explain-error"), (error) => error.textContent).join(" | ");
