Feature: A patient sees no other patient on the Patients page
  The patient registry is for hospital staff (UI_TEST_DESIGN UI-NEG-05). A patient who opens the Patients page
  receives nothing of another patient, on the page or in any data the browser downloads (R-003), and sees a short
  explanation instead of the registry (R-067; RISK_REGISTER Q-015, Q-018, Q-019, Q-030). The browser signs in on
  the real Keycloak page; data is synthetic and created for each scenario (BUSINESS_FLOWS §4).

  To repeat a scenario by hand: as admin.user, create a service if none exists (POST /api/Service; a patient needs
  one) and register a patient record with a new email (POST /api/Patient); create a Keycloak account with that same
  email, the Patient role and a password, sign in as it once (its profile exists only after its first API call), and
  link it to the record (PUT /api/User/{id}/link with its patientId; a patient link needs matching emails, R-008).
  Then create a second patient with a name and email address you will search for. Open the browser's developer tools
  on the Network tab before you open the Patients page. The Patients menu item is hidden from patients (Q-018), so
  every scenario reaches the page by typing its address. Only fetch and XHR responses carry data to the page; the
  HTML, JavaScript and CSS come from the static build.

  Background:
    Given the administrator has linked a new patient's own Keycloak account to their new patient record
    And another patient is registered

  @R-003 @F-10.4
  Scenario: Nothing of another patient reaches a patient's browser on the Patients page
    Given "the patient" has signed in to the web application through the Keycloak login page
    When they open the Patients page by typing its address, because their menu has no link to it
    Then no fetch or XHR response in the browser's network log contains the other patient's name or email address
    And the page shows nothing of the other patient
    And GET /api/Patient with their own token is refused with 403, with nothing of the other patient

  @R-003 @F-02.1
  Scenario: A nurse on the Patients page receives the other patient
    Given "nurse.user" has signed in to the web application through the Keycloak login page
    When they open the Patients page by typing its address
    Then the browser's network log has one GET /api/Patient whose response contains the other patient's name and email address
    And the page lists the other patient
    And GET /api/Patient with their own token answers 200, with the other patient

  @R-067
  Scenario: A patient sees the explanation instead of the patient registry
    Given "the patient" has signed in to the web application through the Keycloak login page
    When they open the Patients page by typing its address, because their menu has no link to it
    Then the page shows only "The patient list is only available to hospital staff."
    And the page title is "Patients List Page"
    And the browser's network log shows no request to /api/Patient
