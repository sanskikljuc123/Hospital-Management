Feature: Editing the catalogue in the web application keeps what the form does not change
  The administrator edits doctors, patients and services through the web application. The API's PUT replaces
  every field, so the form must send back what it does not show. Every check compares the web application with
  what the API stored. Data is synthetic and created for each scenario (BUSINESS_FLOWS §4).

  To repeat a scenario by hand: sign in as amelia.hart (Admin) and create the department, service, doctor or patient named in
  the Given through the API (POST /api/Department, /api/Service, /api/Doctor, /api/Patient) with the administrator's
  token, and note each record's GET /api/<Type>/:id before the edit. Open the browser's developer tools on the
  Network tab before you save. The tests open each page by typing its address; the menu leads to the same page. For
  the birthday scenarios, set the browser's time zone first (developer tools, Sensors, Timezone override).

  Background:
    Given the administrator has signed in to the web application through the Keycloak login page

  @R-059
  Scenario: Renaming a doctor keeps their birthday, department and services
    Given a doctor born on "1980-01-02" with a department and a service
    When the administrator changes the doctor's first name on the Doctors page and clicks "Update Doctor"
    Then the browser's network log shows the save as a PUT answered with 200
    And the list shows the doctor's new name
    And GET /api/Doctor/:id shows the new first name and every other field unchanged, including birthday, department and services

  @R-059
  Scenario: Renaming a patient keeps their email address
    Given a patient with an email address
    When the administrator changes the patient's last name on the Patients page and clicks "Update Patient"
    Then the browser's network log shows the save as a PUT answered with 200
    And the list shows the patient's new name
    And GET /api/Patient/:id shows the new name and every other field unchanged, including email address, phone and service

  @R-059
  Scenario: Changing a service's description keeps its department
    Given a service with a department
    When the administrator changes the service's description on the Services page and clicks "Update Service"
    Then the browser's network log shows the save as a PUT answered with 200
    And GET /api/Service/:id shows the new description and every other field unchanged, including the department

  @R-060
  Scenario Outline: A birthday picked in the web application is saved as that day
    Given a service with a department
    When the administrator, in the time zone <zone>, adds a doctor born on "<birthday>" on the Doctors page with that service
    Then the browser's network log shows the save as a POST answered with 201
    And GET /api/Doctor/:id for the new doctor returns the birthday "<birthday>" at 00:00 UTC
    And editing the new doctor shows the birthday "<birthday>"

    @timezone:Europe/Sarajevo
    Examples: east of UTC
      | zone            | birthday   |
      | Europe/Sarajevo | 1980-01-02 |

    @timezone:America/New_York
    Examples: west of UTC
      | zone             | birthday   |
      | America/New_York | 1980-01-02 |

    # São Paulo moved its clocks from 23:59:59 to 01:00 on the night to 4 November 2018, so that day had no local
    # midnight (tz database; UI_TEST_DESIGN UI-BND-07, Q-m).
    @timezone:America/Sao_Paulo
    Examples: on a day without a local midnight
      | zone              | birthday   |
      | America/Sao_Paulo | 2018-11-04 |
