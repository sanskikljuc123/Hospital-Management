Feature: Editing doctors, patients and services keeps what was not changed
  The administrator edits doctors, patients and services on the pages of the web application.
  Some fields are not in the form, or are written differently there, and must still come back unchanged.
  The administrator signs in with the test account amelia.hart.

  Background:
    Given the administrator has signed in

  @R-059
  Scenario Outline: Changing one field keeps every other field
    Why: the form sends the whole record, so a field that it forgets would be lost without anybody noticing.
    Fails when: the change is not stored, or any other field is different or empty afterwards.

    Given the administrator has added a service
    And the administrator has added a doctor who offers that service
    And the administrator has registered a patient for that service
    And every field of the <record> that can be filled in has a value
    When the administrator changes the <field> of the <record> on the <page> page
    Then the list shows the new <field> of the <record>
    And the new <field> of the <record> is stored
    And every other field of the <record> is stored as before

    Examples:
      | record  | field       | page     |
      | doctor  | first name  | Doctors  |
      | patient | last name   | Patients |
      | service | description | Services |

  @R-060
  Scenario Outline: A birthday is saved as the day that was picked
    Why: a computer in another time zone could save the day before or after.
    Fails when: the stored or the shown birthday is not the one that was picked.

    Given the clock of the browser is in the time zone <time zone>
    When the administrator adds a doctor born on <birthday> on the Doctors page
    Then the birthday of the new doctor is stored as <birthday>
    And the edit form of the new doctor shows the birthday <birthday>

    @timezone:Europe/Sarajevo
    Examples: where the day starts earlier than in London
      | time zone       | birthday   |
      | Europe/Sarajevo | 1980-01-02 |

    @timezone:America/New_York
    Examples: where the day starts later than in London
      | time zone        | birthday   |
      | America/New_York | 1980-01-02 |

    @timezone:America/Sao_Paulo
    Examples: on a day that had no midnight, because the clocks were moved from 23:59:59 to 01:00
      | time zone         | birthday   |
      | America/Sao_Paulo | 2018-11-04 |

# A save is a PUT answered with 200, a new doctor a POST answered with 201. The PUT replaces every field of the record. A
# birthday is stored as that day at 00:00 UTC. The @timezone tags set the browser's time zone. São Paulo: tz database;
# UI_TEST_DESIGN UI-BND-07, Q-m.
# To repeat by hand: as amelia.hart create the service, doctor and patient through the API (POST /api/Service, /api/Doctor,
# /api/Patient) and note each record's GET /api/<Type>/:id before the edit. Edit it on its page, and compare it with GET
# afterwards. For the birthdays, set the browser's time zone first (developer tools, Sensors, Timezone override).
