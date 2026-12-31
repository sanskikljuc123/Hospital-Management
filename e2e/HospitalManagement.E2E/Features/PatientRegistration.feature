Feature: Registering a patient by a double click registers the person once
  Nina Kovac is the new patient. On the screen a random code follows this name, for example "Nina Kovac 4f2a91c0".
  The administrator signs in with the test account amelia.hart, the nurse with emily.carter.

  @R-049 @F-02.8
  Scenario: A double click on "Create Patient" registers the person once
    Why: a patient who is in the list twice has two half medical histories.
    Fails when: the patient is in the list twice or not at all, or the browser sends the registration twice.

    Given the administrator has signed in
    And the administrator has added a service
    And the nurse has signed in to the web application
    And the nurse has filled in the form for the new patient "Nina Kovac" on the Patients page
    When the nurse double-clicks "Create Patient"
    Then patient "Nina Kovac" is in the list of patients once
    And the browser sent the registration once

# The registration is one POST /api/Patient, answered with 201 (UI_TEST_DESIGN UI-CON-01; RISK_REGISTER Q-053, Q-054, Q-055).
# To repeat by hand: as amelia.hart create a service (POST /api/Service) and note its name. Sign in as emily.carter, open the
# browser's developer tools on the Network tab, open the Patients page by typing its address, click "Add a new Patient" and
# fill in the form with that service and an email address no patient has. A double click is two clicks in quick
# succession, as a mouse double-click sends them.
