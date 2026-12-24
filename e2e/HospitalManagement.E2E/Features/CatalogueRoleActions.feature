Feature: Each role sees only the catalogue actions it may use, and the API refuses the rest
  Only an administrator changes doctors and services; a nurse registers and edits patients but does not archive them
  (SECURITY_TESTING §2). The pages hide every action a role may not use (R-067, RISK_REGISTER Q-015), and the API
  refuses it with an empty 403 when the request is sent anyway (R-005). The browser signs in on the real Keycloak page,
  and the forced requests carry the token that browser holds (UI_TEST_DESIGN Q-m). Data is synthetic and created for
  each scenario (BUSINESS_FLOWS §4).

  To repeat a scenario by hand: as amelia.hart (Admin), create a service (POST /api/Service), a doctor without services
  (POST /api/Doctor) and a patient registered to a second service (POST /api/Patient). Sign in as the user of the
  scenario and open the Doctors, Services and Patients pages by typing their addresses. For the forced requests, copy
  the Authorization header of any /api request from the browser's developer tools (Network tab) and send the requests
  of the scenario with it, for example with curl. "the patient" is a new Keycloak account with the Patient role and no
  patient record. The administrator checks the outcome with GET /api/Doctor, GET /api/Service and GET /api/Patient/:id.

  Background:
    Given the administrator has created a doctor, a service and a patient through the API

  @R-067 @F-15.6
  Scenario: The administrator sees every action on the Doctors, Services and Patients pages
    Given "amelia.hart" has signed in to the web application through the Keycloak login page
    Then the catalogue pages offer exactly these actions
      | page     | above the list    | on the row         |
      | Doctors  | Add a new Doctor  | View, Edit, Delete |
      | Services | Add a new service | View, Edit, Delete |
      | Patients | Add a new Patient | View, Edit, Delete |

  @R-067 @F-15.6
  Scenario: A doctor sees only View on the Doctors, Services and Patients pages
    Given "oliver.bennett" has signed in to the web application through the Keycloak login page
    Then the catalogue pages offer exactly these actions
      | page     | above the list | on the row |
      | Doctors  |                | View       |
      | Services |                | View       |
      | Patients |                | View       |

  @R-067 @F-15.6 @F-02.17
  Scenario: A nurse adds and edits patients but only views doctors and services
    Given "emily.carter" has signed in to the web application through the Keycloak login page
    Then the catalogue pages offer exactly these actions
      | page     | above the list    | on the row |
      | Doctors  |                   | View       |
      | Services |                   | View       |
      | Patients | Add a new Patient | View, Edit |

  @R-067 @F-15.6
  Scenario: A patient sees only View on the Doctors and Services pages
    Given a new patient account with no patient record
    And "the patient" has signed in to the web application through the Keycloak login page
    Then the catalogue pages offer exactly these actions
      | page     | above the list | on the row |
      | Doctors  |                | View       |
      | Services |                | View       |

  @R-005 @F-15.12
  Scenario: The administrator's own token adds, changes and deletes a doctor and a service
    Given "amelia.hart" has signed in to the web application through the Keycloak login page
    When they send POST, PUT and DELETE to /api/Doctor and /api/Service with the token their browser holds
    Then the six requests are answered 201, 200 and 204 for the doctor and 201, 200 and 204 for the service
    And the administrator finds the new doctor and the new service, and neither of the two deleted

  @R-005 @R-067 @F-15.12
  Scenario Outline: A <role> who forces a change of doctors or services with their own token is refused, and nothing changes
    Given "<user>" has signed in to the web application through the Keycloak login page
    When they send POST, PUT and DELETE to /api/Doctor and /api/Service with the token their browser holds
    Then each of the six requests is answered 403 with an empty body
    And the administrator finds the doctor and the service unchanged, and no new doctor or service

    Examples:
      | role   | user           |
      | doctor | oliver.bennett |
      | nurse  | emily.carter   |

  @R-005 @R-067 @F-15.12
  Scenario: A patient who forces a change of doctors or services with their own token is refused, and nothing changes
    Given a new patient account with no patient record
    And "the patient" has signed in to the web application through the Keycloak login page
    When they send POST, PUT and DELETE to /api/Doctor and /api/Service with the token their browser holds
    Then each of the six requests is answered 403 with an empty body
    And the administrator finds the doctor and the service unchanged, and no new doctor or service

  @R-005 @R-067 @F-02.17
  Scenario: A nurse who forces the archive of a patient with her own token is refused, and the patient stays active
    Given "emily.carter" has signed in to the web application through the Keycloak login page
    When they send DELETE /api/Patient/:id for the patient with the token their browser holds
    Then the request is answered 403 with an empty body
    And the administrator finds the patient active and unchanged
