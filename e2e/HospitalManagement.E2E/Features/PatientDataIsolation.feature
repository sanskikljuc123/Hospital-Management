@R-001 @R-002 @R-162
Feature: A patient's browser receives nothing of another patient
  A linked patient opens Home, Doctors, Services, Appointments, Admissions and Medical Records from the menu, and the
  Patients page by typing its address (UI_TEST_DESIGN UI-SEC-04). Whatever data the browser downloads there names only the patient
  themselves: no other patient's id, name, email address or diagnosis (R-001 records, R-002 appointments, R-162 stays). No page a
  patient opens asks for a patient profile, so another patient's profile (R-003) is left to PatientRegistry.feature
  (UI-NEG-05). Only fetch and XHR responses carry data to the page (RISK_REGISTER Q-093). The last two
  steps show that the other patient's appointments and stay exist, so their absence from the patient's pages means something (rule 21).

  To repeat by hand: prepare the data as in ClinicalJourney.feature, then sign the other patient's record as its doctor
  (POST /api/MedicalRecord/:id/sign, revision 1), and let the first doctor record and sign a diagnosis for the patient. As the first doctor also
  admit both patients to Cardiology and discharge them (POST /api/Admission, then /api/Admission/:id/discharge).
  As amelia.hart note both patients' id, name and email address (GET /api/Patient/:id). Sign in as the patient with the
  browser's Network tab open, open each page, and read every "patientId" and "patientName" in the fetch/XHR responses;
  search them for the other patient's name, email address and diagnosis.

  Background:
    Given a new patient's own Keycloak account is linked to their new patient record at its first sign-in
    And the administrator has linked a new doctor's own Keycloak account to a new doctor profile in Cardiology
    And another patient has a medical record written by another linked doctor
    And the administrator has booked an appointment for the other patient with that doctor
    And the other doctor has signed the other patient's record
    And "the doctor" calls the API with the token from their own Keycloak sign-in
    And the doctor has recorded the diagnosis "Seasonal influenza" for the linked patient through POST /api/MedicalRecord
    And the doctor has signed the record through POST /api/MedicalRecord/:id/sign
    And the doctor has admitted both patients to Cardiology and discharged them through POST /api/Admission
    And the administrator has noted both patients' id, name and email address through GET /api/Patient/:id

  @F-10.7
  Scenario: Nothing of another patient reaches a patient's browser on any page they can open
    Given "the patient" has signed in to the web application through the Keycloak login page
    When they open each page of their menu, each until the API has answered the requests it makes:
      | Page            | Requests                                                                                                                     |
      | Home            |                                                                                                                              |
      | Doctors List    | GET /api/doctor, GET /api/Department, GET /api/Service                                                                       |
      | Services List   | GET /api/Service, GET /api/Department                                                                                        |
      | Appointments    | GET /api/User/me, GET /api/doctor, GET /api/Service, GET /api/Appointment                                                    |
      | Admissions      | GET /api/User/me, GET /api/Admission, GET /api/Department                                                                    |
      | Medical Records | GET /api/User/me, GET /api/MedicalRecord, GET /api/MedicalRecord/correction-requests, GET /api/Appointment, GET /api/Admission |
    And they also open the Patients page by typing its address, because their menu has no link to it
    Then their menu offered exactly the pages of that table, in that order
    And each page made exactly the API requests of that table, each answered with 200, and the Patients page none
    And every "patientId" and "patientName" in the browser's network log is the patient's own
    And no fetch or XHR response in the browser's network log contains the other patient's name, email address or diagnosis
    And GET /api/Appointment?patientId= as the administrator still lists only the other patient's own appointments
    And GET /api/Admission as the administrator lists the other patient's stay
