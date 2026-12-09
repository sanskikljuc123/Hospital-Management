/** Empty or only spaces is "no value": sent as null, on create and on edit (RISK_REGISTER Q-129, decision 6). */
export const blankToNull = (text?: string | null): string | null => (text?.trim() ? text : null);
