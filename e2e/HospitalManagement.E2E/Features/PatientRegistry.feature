Feature: Only hospital staff see the list of patients
  A patient who opens the Patients page sees a short explanation, and the browser receives nothing of another patient.

  Marko Juric is the other patient, whose data a patient must not see. On the screen a random code follows the name, for
  example "Marko Juric 4f2a91c0". The nurse stands for the hospital staff. The administrator, the
  patient and the nurse sign in with the test accounts amelia.hart, lucy.fletcher and emily.carter.
  The menu has no link to the Patients page for a patient, so everybody opens it by typing its address.

  Background:
    Given the administrator has registered these people
      | name        | role    | department | account |
      | Marko Juric | patient |            | no      |

  @R-003 @F-10.4 @F-02.1
  Scenario Outline: Only hospital staff receive the data of another patient on the Patients page
    Why: the list of patients shows who is treated in the hospital.
    Fails when: a patient receives the name or email address of Marko Juric, or a nurse does not.
    The row of the nurse shows that the test finds this data where it is.

    Given a <role> has signed in to the web application
    When the <role> opens the Patients page by typing its address
    Then the name and email address of patient "Marko Juric" are <received> by the browser
    And the name of patient "Marko Juric" is <shown> on the page

    Examples:
      | role    | received     | shown     |
      | patient | not received | not shown |
      | nurse   | received     | shown     |

  @R-003 @F-10.4 @F-02.1
  Scenario Outline: Only hospital staff may see the list of patients
    Why: the page of a patient does not ask for the list, but a person could ask the server for it without the page.
    Fails when: a patient receives the list, or a nurse does not.

    Given a <role> has signed in
    When the <role> asks for the list of patients
    Then the request is <answer>

    Examples:
      | role    | answer   |
      | patient | refused  |
      | nurse   | accepted |

  @R-067
  Scenario: A patient sees an explanation instead of the list
    Why: an empty page would look like a fault.
    Fails when: the patient sees anything but the explanation, or the browser asks the server for patients.

    Given a patient has signed in to the web application
    When the patient opens the Patients page by typing its address
    Then the page shows only "The patient list is only available to hospital staff."
    And the page title is "Patients List Page"
    And the browser did not ask the server for patients

# "accepted" is the code 200 for GET /api/Patient with a list that has Marko Juric. "refused" is 403 without any explanation.
# UI_TEST_DESIGN UI-NEG-05; RISK_REGISTER Q-015, Q-018, Q-019, Q-030, Q-052. The browser's fetch and XHR answers are searched: only they
# carry data to the page; the HTML, JavaScript and CSS come from the static build.
# To repeat by hand: as amelia.hart register a patient (POST /api/Patient), open the browser's developer tools on the
# Network tab, sign in, and type the address of the Patients page.
