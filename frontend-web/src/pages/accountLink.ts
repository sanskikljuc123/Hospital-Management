/** The Account column of the Nurses and Doctors pages: who has signed in and been linked yet (Q-146 5, Q-147). */
export const LINKED_PREFIX = "Linked: ";
export const WAITING_FOR_SIGN_IN = "Waiting for first sign-in";

/** "Linked: <user name>" for a linked profile, otherwise "Waiting for first sign-in". */
export const accountLabel = (linkedUserName: string | null | undefined): string =>
  linkedUserName ? `${LINKED_PREFIX}${linkedUserName}` : WAITING_FOR_SIGN_IN;
