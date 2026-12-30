Feature: Registering a patient in the web application registers the person once
  A nurse registers patients on the Patients page. One email address belongs to one patient (RISK_REGISTER Q-053),
  and a double click on "Create Patient" must not register the person twice (UI_TEST_DESIGN UI-CON-01; Q-054, Q-055).
  The browser signs in on the real Keycloak page; data is synthetic and created for each scenario (BUSINESS_FLOWS §4).

  To repeat the scenario by hand: as amelia.hart (Admin), create a service (POST /api/Service) and note its name. Sign in as
  emily.carter and open the browser's developer tools on the Network tab before you click "Create Patient". Use an
  email address no patient has, for example one with the current date and time in it. A double click is two clicks
  in quick succession, as a mouse double-click sends them.

  @R-049 @F-02.8
  Scenario: A double click on "Create Patient" registers the person once
    Given a service patients can be registered to
    And "emily.carter" has signed in to the web application through the Keycloak login page
    When they open the Patients page by typing its address
    And they click "Add a new Patient" and fill in a name, a date of birth, a phone number, an email address no patient has, typed twice, and that service
    And they double-click "Create Patient"
    Then the browser's network log shows exactly one POST /api/Patient, answered with 201
    And GET /api/Patient with their own token lists exactly one patient with that email address
