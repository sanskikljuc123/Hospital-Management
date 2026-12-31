Feature: Each role may do only its own actions on doctors, services and patients
  Only an administrator changes doctors and services and archives patients. A nurse also adds and edits patients.
  The pages show nobody a button they may not use, and the server refuses the change when it is sent without the button.
  Each role signs in with its own test account: amelia.hart (administrator), oliver.bennett (doctor), emily.carter
  (nurse) and lucy.fletcher (patient).
  The patient of the test uses another service, because a service that a patient uses cannot be deleted.

  Background:
    Given the administrator has signed in
    And the administrator has added a doctor
    And the administrator has added a service
    And the administrator has registered a patient for another service

  @R-067 @F-15.6 @F-02.17
  Scenario Outline: The buttons each role sees
    Why: a button for something a person may not do only leads to a refusal, and a missing one stops their work.
    Fails when: a button is missing, or there is one that is not in the table.
    A patient is not in the table for the Patients page: PatientRegistry.feature checks what a patient sees there.

    Given the <role> has signed in to the web application
    When the <role> opens the <page> page
    Then the buttons above the list are "<above the list>"
    And the buttons in the row that the administrator added are "<in the row>"

    Examples:
      | role          | page     | above the list            | in the row         |
      | administrator | Doctors  | Add a new Doctor, search  | View, Edit, Delete |
      | administrator | Services | Add a new service, search | View, Edit, Delete |
      | administrator | Patients | Add a new Patient, search | View, Edit, Delete |
      | doctor        | Doctors  | search                    | View               |
      | doctor        | Services | search                    | View               |
      | doctor        | Patients | search                    | View               |
      | nurse         | Doctors  | search                    | View               |
      | nurse         | Services | search                    | View               |
      | nurse         | Patients | Add a new Patient, search | View, Edit         |
      | patient       | Doctors  | search                    | View               |
      | patient       | Services | search                    | View               |

  @R-005 @R-067 @F-15.12
  Scenario Outline: Changing doctors and services without the buttons
    Why: hiding a button does not stop a person who sends the request to the server without it.
    Fails when: a role may do more or less than the table says, or a refused change is stored all the same.
    The row of the administrator shows that the requests are right, so a refusal is about the role.

    Given the <role> has signed in
    When the <role> sends these requests straight to the server
      | add a doctor       |
      | change the doctor  |
      | delete the doctor  |
      | add a service      |
      | change the service |
      | delete the service |
    Then each request is <answer>
    And each change is <result>

    Examples:
      | role          | answer   | result     |
      | administrator | accepted | stored     |
      | doctor        | refused  | not stored |
      | nurse         | refused  | not stored |
      | patient       | refused  | not stored |

  @R-005 @R-067 @F-02.17
  Scenario Outline: Archiving a patient without the button
    Why: an archived patient disappears from the hospital's list of patients, so only an administrator may do it.
    Fails when: a role may do more or less than the table says, or a refused patient is archived all the same.

    Given the <role> has signed in
    When the <role> sends the request to archive the patient
    Then the request to archive is <answer>
    And the patient is <result>

    Examples:
      | role          | answer   | result       |
      | administrator | accepted | archived     |
      | doctor        | refused  | not archived |
      | nurse         | refused  | not archived |
      | patient       | refused  | not archived |

# The requests are POST /api/Doctor and /api/Service to add, PUT and DELETE /api/Doctor/:id and /api/Service/:id to change and
# delete, and DELETE /api/Patient/:id to archive. "accepted" is the code 201 for POST, 200 for PUT and 204 for DELETE. "refused" is 403 without any explanation.
# After every request the administrator reads the record again: "stored" and "not stored" compare it with the one before.
# SECURITY_TESTING §2, RISK_REGISTER Q-015, UI_TEST_DESIGN Q-m.
# To repeat by hand: as amelia.hart, create a service (POST /api/Service), a doctor without services (POST /api/Doctor) and a
# patient registered to another service (POST /api/Patient). Sign in with the role's account and open the pages by typing
# their addresses. For the requests, copy the Authorization header of any /api request from the browser's developer tools
# (Network tab) and send them with it, for example with curl. Read the outcome as amelia.hart with GET.
