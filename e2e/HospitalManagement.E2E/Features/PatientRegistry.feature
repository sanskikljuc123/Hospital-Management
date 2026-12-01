Feature: A patient sees no other patient on the Patients page
  The patient registry is for hospital staff (UI_TEST_DESIGN UI-NEG-05). A patient who opens the Patients page
  receives nothing of another patient, on the page or in any data the browser downloads (R-003), and sees a short
  explanation instead of the registry (R-067; RISK_REGISTER Q-015, Q-018, Q-019, Q-030). The browser signs in on
  the real Keycloak page; data is synthetic and created for each scenario (BUSINESS_FLOWS §4).

  Background:
    Given the administrator has linked "patient.user" to a new patient record
    And another patient is registered

  @R-003 @F-10.4
  Scenario: Nothing of another patient reaches a patient's browser on the Patients page
    Given "patient.user" works in the web application
    When they open the Patients page
    Then no data the browser received contains the other patient's name or email address
    And the page shows nothing of the other patient
    And the API refuses the patient list to their own token with 403, with nothing of the other patient

  @R-003 @F-02.1
  Scenario: A nurse on the Patients page receives the other patient
    Given "nurse.user" works in the web application
    When they open the Patients page
    Then the patient list the browser received contains the other patient's name and email address
    And the page lists the other patient
    And the API gives the patient list to their own token, with the other patient

  @R-067
  Scenario: A patient sees the explanation instead of the patient registry
    Given "patient.user" works in the web application
    When they open the Patients page
    Then the page shows only "The patient list is only available to hospital staff."
    And the page title is "Patients List Page"
    And the web application does not ask the API for the patient list
