Feature: Each role sees and may do only its own actions on the Doctors, Services and Patients pages
  Only an administrator changes doctors and services. A nurse adds and changes patients but does not archive them. The
  pages show nobody a button they may not use, and the server refuses the change when it is sent without the button.
  The test creates doctor Ana Babic, Marko Juric, Nina Kovac and the service "Blood pressure check". On the screen a
  random code follows these names, for example "Marko Juric 4f2a91c0". Everybody else is always in the test system.
  Every role also sees the search button above each list.

  Background:
    Given administrator Amelia Hart has signed in
    And administrator Amelia Hart has added doctor Ana Babic to the list of doctors, without a department
    And administrator Amelia Hart has added "Blood pressure check" to the list of services
    And administrator Amelia Hart has created a patient record for Marko Juric

  @R-067 @F-15.6
  Scenario: An administrator sees the buttons for adding, changing and deleting
    Why: the hospital's lists can be kept up to date only if somebody can change them.
    Fails when: a button is missing for administrator Amelia Hart, or there is one that nobody expects.

    Given administrator Amelia Hart has signed in to the web application
    When administrator Amelia Hart opens the Doctors page
    Then the only buttons above the list of doctors are the search button and "Add a new Doctor"
    And the only buttons next to doctor Ana Babic are "View", "Edit" and "Delete"
    When administrator Amelia Hart opens the Services page
    Then the only buttons above the list of services are the search button and "Add a new service"
    And the only buttons next to "Blood pressure check" are "View", "Edit" and "Delete"
    When administrator Amelia Hart opens the Patients page
    Then the only buttons above the list of patients are the search button and "Add a new Patient"
    And the only buttons next to Marko Juric are "View", "Edit" and "Delete"

  @R-067 @F-15.6
  Scenario: A doctor sees no button for changing doctors, services or patients
    Why: only an administrator changes doctors and services, and only a nurse or an administrator changes patients.
    Fails when: doctor Oliver Bennett sees a button for adding, editing or deleting.

    Given doctor Oliver Bennett has signed in to the web application
    When doctor Oliver Bennett opens the Doctors page
    Then the only button above the list of doctors is the search button
    And the only button next to doctor Ana Babic is "View"
    When doctor Oliver Bennett opens the Services page
    Then the only button above the list of services is the search button
    And the only button next to "Blood pressure check" is "View"
    When doctor Oliver Bennett opens the Patients page
    Then the only button above the list of patients is the search button
    And the only button next to Marko Juric is "View"

  @R-067 @F-15.6 @F-02.17
  Scenario: A nurse sees the buttons for adding and editing patients, but not for deleting them
    Why: a nurse registers patients, and only an administrator archives them.
    Fails when: nurse Emily Carter misses a button for patients, or sees one for changing doctors or services or for
    deleting a patient.

    Given nurse Emily Carter has signed in to the web application
    When nurse Emily Carter opens the Doctors page
    Then the only button above the list of doctors is the search button
    And the only button next to doctor Ana Babic is "View"
    When nurse Emily Carter opens the Services page
    Then the only button above the list of services is the search button
    And the only button next to "Blood pressure check" is "View"
    When nurse Emily Carter opens the Patients page
    Then the only buttons above the list of patients are the search button and "Add a new Patient"
    And the only buttons next to Marko Juric are "View" and "Edit"

  @R-067 @F-15.6
  Scenario: A patient sees no button for changing doctors or services
    Why: only an administrator changes doctors and services.
    Fails when: Nina Kovac sees a button for adding, editing or deleting.
    Nina Kovac has no patient record, because these two pages do not need one. PatientRegistry.feature checks what a
    patient sees on the Patients page.

    Given Nina Kovac has an account with the role "Patient"
    And the hospital has not created a patient record for Nina Kovac
    And Nina Kovac has signed in to the web application
    When Nina Kovac opens the Doctors page
    Then the only button above the list of doctors is the search button
    And the only button next to doctor Ana Babic is "View"
    When Nina Kovac opens the Services page
    Then the only button above the list of services is the search button
    And the only button next to "Blood pressure check" is "View"

  @R-005 @F-15.12
  Scenario: The server accepts an administrator's changes to doctors and services
    Why: the next two scenarios send the same requests as other roles, so a refusal there is about the role and not
    about the request.
    Fails when: a request of administrator Amelia Hart is refused, or is accepted but not stored.

    When administrator Amelia Hart sends these requests straight to the server, without the buttons
      | add a new doctor              | POST /api/Doctor     |
      | change doctor Ana Babic       | PUT /api/Doctor/:id  |
      | add a new service             | POST /api/Service    |
      | change "Blood pressure check" | PUT /api/Service/:id |
    Then the server accepts them with the codes 201, 200, 201 and 200
    And administrator Amelia Hart finds the new doctor and the new service
    And administrator Amelia Hart finds doctor Ana Babic and "Blood pressure check" changed as sent
    When administrator Amelia Hart sends these requests straight to the server, without the buttons
      | delete doctor Ana Babic       | DELETE /api/Doctor/:id  |
      | delete "Blood pressure check" | DELETE /api/Service/:id |
    Then the server accepts them with the codes 204 and 204
    And administrator Amelia Hart no longer finds doctor Ana Babic or "Blood pressure check" (404)

  @R-005 @R-067 @F-15.12
  Scenario Outline: The server refuses a <role> who changes doctors or services
    Why: hiding a button does not stop a person who sends the request without it.
    Fails when: a request of <person> is accepted, or is refused but stored all the same.

    Given <person> has signed in
    When <person> sends these requests straight to the server, without the buttons
      | add a new doctor              | POST /api/Doctor        |
      | change doctor Ana Babic       | PUT /api/Doctor/:id     |
      | delete doctor Ana Babic       | DELETE /api/Doctor/:id  |
      | add a new service             | POST /api/Service       |
      | change "Blood pressure check" | PUT /api/Service/:id    |
      | delete "Blood pressure check" | DELETE /api/Service/:id |
    Then all six requests of <person> are refused, without any explanation in the answer (403)
    And administrator Amelia Hart finds doctor Ana Babic and "Blood pressure check" unchanged
    And administrator Amelia Hart finds no new doctor and no new service

    Examples:
      | role   | person                |
      | doctor | doctor Oliver Bennett |
      | nurse  | nurse Emily Carter    |

  @R-005 @R-067 @F-15.12
  Scenario: The server refuses a patient who changes doctors or services
    Why: hiding a button does not stop a person who sends the request without it.
    Fails when: a request of Nina Kovac is accepted, or is refused but stored all the same.
    Nina Kovac has no patient record, because the refusal must come from the role alone.

    Given Nina Kovac has an account with the role "Patient"
    And the hospital has not created a patient record for Nina Kovac
    And Nina Kovac has signed in
    When Nina Kovac sends these requests straight to the server, without the buttons
      | add a new doctor              | POST /api/Doctor        |
      | change doctor Ana Babic       | PUT /api/Doctor/:id     |
      | delete doctor Ana Babic       | DELETE /api/Doctor/:id  |
      | add a new service             | POST /api/Service       |
      | change "Blood pressure check" | PUT /api/Service/:id    |
      | delete "Blood pressure check" | DELETE /api/Service/:id |
    Then all six requests of Nina Kovac are refused, without any explanation in the answer (403)
    And administrator Amelia Hart finds doctor Ana Babic and "Blood pressure check" unchanged
    And administrator Amelia Hart finds no new doctor and no new service

  @R-005 @R-067 @F-02.17
  Scenario: The server refuses a nurse who archives a patient
    Why: an archived patient disappears from the hospital's list of patients, so only an administrator may do it.
    Fails when: the request is accepted, or is refused but Marko Juric is archived all the same.

    Given nurse Emily Carter has signed in
    When nurse Emily Carter sends this request straight to the server, without the button
      | archive Marko Juric | DELETE /api/Patient/:id |
    Then the request of nurse Emily Carter is refused, without any explanation in the answer (403)
    And administrator Amelia Hart finds Marko Juric in the list of patients and unchanged

# SECURITY_TESTING §2, RISK_REGISTER Q-015, UI_TEST_DESIGN Q-m.
# To repeat by hand: as amelia.hart, create a service (POST /api/Service), a doctor without services (POST /api/Doctor) and a
# patient registered to a second service (POST /api/Patient). Sign in as the person of the scenario and open the Doctors,
# Services and Patients pages by typing their addresses. For the requests, copy the Authorization header of any /api request
# from the browser's developer tools (Network tab) and send the requests of the table with it, for example with curl. Nina
# Kovac is a new Keycloak account with the Patient role and an email that no patient record has. The administrator checks
# the outcome with GET /api/Doctor, GET /api/Service and GET /api/Patient/:id.
