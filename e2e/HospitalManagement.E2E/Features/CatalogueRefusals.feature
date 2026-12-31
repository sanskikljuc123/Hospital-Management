Feature: When something cannot be deleted, the page says why
  A service that a patient still uses, and a patient who still has an appointment, cannot be deleted.
  Nina Kovac is the patient and Ana Babic the doctor of the appointment. On the screen a random code follows these names,
  for example "Nina Kovac 4f2a91c0". The administrator signs in with the test account amelia.hart.

  @R-019 @R-062 @F-15.13
  Scenario: A service that a patient still uses cannot be deleted
    Why: the patient would be left without the service, and the administrator would not know why nothing happened.
    Fails when: the service is deleted or changed, or the page does not give the reason.

    Given the administrator has signed in
    And the administrator has added a service
    And the administrator has registered a patient for that service
    When the administrator clicks "Delete" next to the service on the Services page
    And the administrator confirms the question "Sure to delete?"
    Then the page shows the message "The service is still used by patients or doctors"
    And the service is still in the list on the page
    And the service is stored as before

  @R-019 @R-062 @F-02.5
  Scenario: A patient with a future appointment cannot be archived
    Why: the doctor would wait for a patient who is no longer in the list of patients.
    Fails when: the patient is archived or changed, the appointment is cancelled, or the page does not give the reason.

    Given the administrator has registered these people
      | name       | role    | department | account |
      | Nina Kovac | patient |            | no      |
      | Ana Babic  | doctor  | Cardiology | no      |
    And the administrator has booked these appointments
      | patient    | doctor    | time       |
      | Nina Kovac | Ana Babic | in 3 weeks |
    When the administrator clicks "Delete" next to patient "Nina Kovac" on the Patients page
    And the administrator confirms the question "Archive this patient? Their appointments and records stay."
    Then the page shows the message "The patient has future appointments. Cancel them before archiving the patient."
    And patient "Nina Kovac" is still in the list on the page
    And the patient "Nina Kovac" is stored as before
    And the appointment of patient "Nina Kovac" with doctor "Ana Babic" has the status "Scheduled"

# The server refuses each delete with 409 and the message, which the page shows as it is (UI_TEST_DESIGN UI-NEG-02,
# UI-NEG-03, D-6; RISK_REGISTER Q-094).
# To repeat by hand: as amelia.hart create the records through the API (POST /api/Service, /api/Doctor, /api/Patient,
# /api/Appointment), open the page by typing its address, click the row's Delete and confirm. Then read the record with
# GET /api/Service/:id, or GET /api/Patient/:id and GET /api/Appointment/:id.
