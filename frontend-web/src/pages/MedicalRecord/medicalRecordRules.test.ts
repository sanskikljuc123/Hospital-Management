import { describe, expect, it } from "vitest";
import { editorLabel, formatVitals, vitalFits } from "./medicalRecordRules";

// The form's limits and the texts the table and history show for vital signs and editors (RISK_REGISTER Q-160, Q-162).
// Literals, not read from the code under test.
const atTheLimit = [
  { field: "systolicMmHg", value: 50 },
  { field: "systolicMmHg", value: 300 },
  { field: "diastolicMmHg", value: 20 },
  { field: "diastolicMmHg", value: 200 },
  { field: "pulseBpm", value: 20 },
  { field: "pulseBpm", value: 300 },
  { field: "temperatureC", value: 30 },
  { field: "temperatureC", value: 45 },
  { field: "temperatureC", value: 36.6 }, // 36.6 * 10 is 365.99999999999994 in binary
  { field: "spO2Percent", value: 50 },
  { field: "spO2Percent", value: 100 },
  { field: "weightKg", value: 0.2 },
  { field: "weightKg", value: 500 },
] as const;
const outsideTheLimit = [
  { field: "systolicMmHg", value: 49 },
  { field: "systolicMmHg", value: 301 },
  { field: "pulseBpm", value: 72.5 },
  { field: "temperatureC", value: 29.9 },
  { field: "temperatureC", value: 45.1 },
  { field: "temperatureC", value: 36.55 },
  { field: "weightKg", value: 0.1 },
  { field: "weightKg", value: 500.1 },
] as const;

describe("vitalFits accepts exactly the API's limits @R-143", () => {
  it.each(atTheLimit)("VitalFits_AtTheLimitOrOneDecimal_IsAccepted ($field $value)", ({ field, value }) => {
    expect(vitalFits(field, value)).toBe(true);
  });

  it.each(outsideTheLimit)(
    "VitalFits_OutsideTheLimitOrTooManyDecimals_IsRefused ($field $value)",
    ({ field, value }) => {
      expect(vitalFits(field, value)).toBe(false);
    },
  );
});

describe("formatVitals shows blood pressure only as a pair @R-065 @R-143", () => {
  it("FormatVitals_HalfABloodPressure_IsLeftOut", () => {
    expect([
      formatVitals({ systolicMmHg: 120, diastolicMmHg: null, pulseBpm: 72 }),
      formatVitals({ systolicMmHg: null, diastolicMmHg: 80, pulseBpm: 72 }),
      formatVitals({ systolicMmHg: 120, diastolicMmHg: 80, pulseBpm: 72 }),
    ]).toEqual(["72 bpm", "72 bpm", "120/80 mmHg · 72 bpm"]);
  });
});

describe("editorLabel names the editor with the role @R-142", () => {
  it("EditorLabel_NameAndRole_IsRoleThenName_OtherwiseNull", () => {
    expect([
      editorLabel("Test Nurse", "Nurse"),
      editorLabel("Test Nurse", null),
      editorLabel(null, "Nurse"),
      editorLabel("", "Doctor"),
    ]).toEqual(["Nurse Test Nurse", null, null, null]);
  });
});
