Feature: A delete the API refuses tells the administrator why and keeps the row
  The API refuses to delete a service that a patient or doctor still uses (R-019), and to archive a patient who has a
  future Scheduled or Confirmed appointment (RISK_REGISTER Q-094). The page shows the API's reason as it is and keeps
  the row, instead of looking as if nothing happened (R-062, UI_TEST_DESIGN D-6). Every check compares the page with
  what the API stored. Data is synthetic and created for each scenario (BUSINESS_FLOWS §4).

  To repeat a scenario by hand: sign in as amelia.hart (Admin) and create the records of the Given through the API
  (POST /api/Service, /api/Doctor, /api/Patient, /api/Appointment with a time a week ahead). Open the browser's
  developer tools on the Network tab, open the page by typing its address, click the row's Delete and confirm. Then
  read the record with GET /api/Service/:id or GET /api/Patient/:id and GET /api/Appointment/:id.

  Background:
    Given the administrator has signed in to the web application through the Keycloak login page

  @R-019 @R-062 @F-15.13
  Scenario: Deleting a service a patient still uses shows the API's reason, and the service stays
    Given a service that a patient is registered to
    When the administrator deletes the service on the Services page and confirms "Sure to delete?"
    Then the browser's network log shows the delete as a DELETE answered with 409
    And the page shows the message "The service is still used by patients or doctors"
    And the Services page still lists the service
    And GET /api/Service/:id shows the service unchanged

  @R-019 @R-062 @F-02.5
  Scenario: Archiving a patient with a future appointment shows the API's reason, and the patient stays active
    Given a patient with a Scheduled appointment a week from now
    When the administrator deletes the patient on the Patients page and confirms "Archive this patient? Their appointments and records stay."
    Then the browser's network log shows the delete as a DELETE answered with 409
    And the page shows the message "The patient has future appointments. Cancel them before archiving the patient."
    And the Patients page still lists the patient
    And GET /api/Patient/:id shows the patient active and unchanged, and the appointment still Scheduled
