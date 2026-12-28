@R-157 @R-159 @R-101 @R-166 @R-167
Feature: A stay from admission to discharge
  A nurse admits a patient to her department, records the pulse on the stay, the doctor adds the diagnosis, signs and
  discharges, and the patient reads their own stay and the signed record. Every step uses the pages of the web
  application as the signed-in user, with real Keycloak tokens against the deployed API (BUSINESS_FLOWS F-22).

  To repeat by hand: prepare the patient and the doctor as in ClinicalJourney.feature, then follow the steps, signing
  out between the users.

  Background:
    Given a new patient's own Keycloak account is linked to their new patient record at its first sign-in
    And the administrator has linked a new doctor's own Keycloak account to a new doctor profile in Cardiology

  @F-22.1 @F-22.7 @F-22.11 @F-22.12 @F-22.18 @F-22.20 @F-22.21 @F-22.22
  Scenario: The record of a stay reaches the patient once it is signed, and the stay ends with the discharge
    Given "emily.carter" has signed in to the web application through the Keycloak login page
    When the nurse admits the patient to Cardiology under the linked doctor on the Admissions page
    Then the Admissions page lists the patient's stay in Cardiology under that doctor as "Open"
    When the nurse records a pulse of 72 bpm on that stay on the Medical Records page
    Then the Medical Records page lists that record with "72 bpm", documented on the stay, as "Draft"
    Given "the patient" has signed in to the web application through the Keycloak login page
    Then the Admissions page lists the patient's stay in Cardiology under that doctor as "Open"
    And the Admissions page offers the patient no action
    And the Medical Records page shows the patient no record
    Given "the doctor" has signed in to the web application through the Keycloak login page
    When the doctor adds the diagnosis "Seasonal influenza" to that record and signs it on the Medical Records page
    And the doctor opens the discharge of the patient with the keyboard on the Admissions page and closes it with Escape
    Then the focus is back on the button that opened it, and the stay is still "Open"
    When the doctor discharges the patient on the Admissions page
    Given "the patient" has signed in to the web application through the Keycloak login page
    Then the Medical Records page shows the patient "Seasonal influenza" and "72 bpm", signed by that doctor and documented on the stay
    And nothing the Medical Records page received names the nurse who measured
    And the Admissions page lists the patient's stay in Cardiology under that doctor as "Discharged"
