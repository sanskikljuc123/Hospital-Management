Feature: Only hospital staff see the list of patients
  A patient who opens the Patients page sees a short explanation, and the browser receives nothing of another patient.

  Nina Kovac is the patient who signs in. Marko Juric is another patient, whose data Nina Kovac must not see.
  An "account" is what a person signs in with. On the screen a random code follows these names, for example "Nina Kovac 4f2a91c0".
  The menu has no link to the Patients page for a patient, so everybody opens it by typing its address.

  Background:
    Given the administrator has registered these people
      | name        | role    | department | account |
      | Nina Kovac  | patient |            | yes     |
      | Marko Juric | patient |            | no      |

  @R-003 @F-10.4 @F-02.1
  Scenario Outline: Who receives the data of another patient
    Why: the list of patients shows who is treated in the hospital.
    Fails when: Nina Kovac receives the name or email address of Marko Juric, or a nurse does not.
    The row of the nurse shows that the test finds this data where it is.

    Given <person> has signed in to the web application
    When <person> opens the Patients page by typing its address
    Then the name and email address of "Marko Juric" are <received> by the browser
    And the name of "Marko Juric" is <shown> on the page

    Examples:
      | person       | received     | shown     |
      | "Nina Kovac" | not received | not shown |
      | the nurse    | received     | shown     |

  @R-003 @F-10.4 @F-02.1
  Scenario Outline: Who may ask the server for the list of patients
    Why: the page of a patient does not ask for the list, but a person could send that request without the page.
    Fails when: Nina Kovac receives the list, or a nurse does not.

    Given <person> has signed in
    When <person> asks the server for the list of patients
    Then the request is <answer>

    Examples:
      | person       | answer   |
      | "Nina Kovac" | refused  |
      | the nurse    | accepted |

  @R-067
  Scenario: A patient sees an explanation instead of the list
    Why: an empty page would look like a fault.
    Fails when: Nina Kovac sees anything but the explanation, or the browser asks the server for patients.

    Given "Nina Kovac" has signed in to the web application
    When "Nina Kovac" opens the Patients page by typing its address
    Then the page shows only "The patient list is only available to hospital staff."
    And the page title is "Patients List Page"
    And the browser did not ask the server for patients

# "accepted" is the code 200 for GET /api/Patient with a list that has Marko Juric. "refused" is 403 without any explanation.
# UI_TEST_DESIGN UI-NEG-05; RISK_REGISTER Q-015, Q-018, Q-019, Q-030, Q-052. The browser's fetch and XHR answers are searched: only they
# carry data to the page; the HTML, JavaScript and CSS come from the static build.
# To repeat by hand: prepare the people as the end of ClinicalJourney.feature says, open the browser's developer tools on the
# Network tab, sign in, and type the address of the Patients page.
