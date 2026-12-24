@R-001 @R-002 @R-010 @R-011 @A-001
Feature: A visit from booking to medical record
  A patient books an appointment, the doctor records a diagnosis, the patient reads their own record and nothing
  of another patient. Every step uses a real Keycloak token from a browser sign-in against the deployed API.

  The steps check the API itself, so after the sign-in every step is an API call; what the appointment and medical
  record pages download is checked by PatientDataIsolation.feature. To repeat a scenario by hand: sign in to the web application as the user, copy the bearer token from any
  /api request in the browser's network log, and send the request the step names with that token. Setup as
  amelia.hart (Admin): create a Keycloak account with the Doctor role and a password, create a doctor profile in the
  Cardiology department (POST /api/Doctor) and link the account to it (PUT /api/User/:id/link with its doctorId); the sample doctors keep
  their own links. For the patient, register a patient record with a new email (POST /api/Patient) and create a Keycloak
  account with that same email (verified), the Patient role and a password; its first sign-in links it to the record
  (RISK_REGISTER Q-105). A user's profile exists only after their first API call, so call GET /api/User/me with their
  token before linking the doctor.

  Background:
    Given a new patient's own Keycloak account is linked to their new patient record at its first sign-in
    And the administrator has linked a new doctor's own Keycloak account to a new doctor profile in Cardiology
    And another patient has a medical record written by another linked doctor
    And the administrator has booked an appointment for the other patient with that doctor

  @F-03.1 @F-10.1
  Scenario: A patient books an appointment and sees only their own appointments
    Given "the patient" calls the API with the token from their own Keycloak sign-in
    When the patient books an appointment with the linked doctor through POST /api/Appointment
    Then GET /api/Appointment lists the appointment with status "Scheduled"
    And GET /api/Appointment?patientId= with the other patient's id still returns only the patient's own appointments

  @F-03.8
  Scenario: A patient cannot book for another patient
    Given "the patient" calls the API with the token from their own Keycloak sign-in
    When the patient tries to book an appointment for the other patient through POST /api/Appointment
    Then the API refuses it with 403
    And GET /api/Appointment?patientId= as the administrator still lists only the other patient's own appointments

  @F-08.1 @F-08.2 @F-10.2 @F-16.4
  Scenario: The doctor's diagnosis reaches the patient, another patient's record stays hidden
    Given "the doctor" calls the API with the token from their own Keycloak sign-in
    When the doctor records the diagnosis "Seasonal influenza" for the linked patient through POST /api/MedicalRecord
    Then GET /api/MedicalRecord/:id shows the linked doctor profile as the record's author
    When the doctor signs the record through POST /api/MedicalRecord/:id/sign
    Given "the patient" calls the API with the token from their own Keycloak sign-in
    Then GET /api/MedicalRecord lists the diagnosis "Seasonal influenza" and only the patient's own records
    And GET /api/MedicalRecord/:id for the other patient's record is refused with 403
    And GET /api/MedicalRecord/2147483647, a record that does not exist, is refused with 403

  @F-09.1 @F-09.4 @F-09.5 @F-17.4 @F-17.6 @R-107
  Scenario: An amendment is kept as a new version that the patient's care team can read
    The doctor works in Cardiology, so emily.carter, the Cardiology nurse, is in the patient's care team and
    james.whitfield, the General Medicine nurse, is not (RISK_REGISTER Q-139, Q-140).
    Given "the doctor" calls the API with the token from their own Keycloak sign-in
    And the doctor has recorded the diagnosis "Common cold" for the linked patient through POST /api/MedicalRecord
    When the doctor amends the diagnosis to "Seasonal influenza" through PUT /api/MedicalRecord/:id
    Given "emily.carter" calls the API with the token from their own Keycloak sign-in
    Then GET /api/MedicalRecord/:id/history shows "Common cold" then "Seasonal influenza"
    Given "james.whitfield" calls the API with the token from their own Keycloak sign-in
    Then GET /api/MedicalRecord/:id/history is refused with 403
    Given "the patient" calls the API with the token from their own Keycloak sign-in
    Then GET /api/MedicalRecord/:id/history is refused with 403
