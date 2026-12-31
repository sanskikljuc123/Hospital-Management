@R-001 @R-002 @R-010 @R-011 @A-001
Feature: Who may see an appointment or a medical record
  A patient books an appointment, a doctor writes a medical record about it, and the patient reads that record but
  nothing of another patient. Staff read it when they treat the patient.
  Everybody signs in on the hospital's sign-in page and then sends requests straight to the server, without the pages.
  PatientDataIsolation.feature checks the pages.

  Nina Kovac is the patient who signs in. Marko Juric is another patient, whose data Nina Kovac must not see, and has no
  account. Doctor Ana Babic treats Nina Kovac and has an appointment with Marko Juric. Doctor Luka Peric treats Marko Juric.
  Nurses Emily Carter and James Whitfield work in two different departments. Administrator Amelia Hart prepares the data.
  An "account" is what a person signs in with. On the screen a random code follows these names, for example "Nina Kovac 4f2a91c0".
  Appointments can be booked only for the future, so one that "has just started" is booked for three seconds later, and
  the doctor writes the medical record as soon as it starts.

  Background:
    Given the administrator has registered these people
      | name        | role    | department | account |
      | Nina Kovac  | patient |            | yes     |
      | Marko Juric | patient |            | no      |
      | Ana Babic   | doctor  | Cardiology | yes     |
      | Luka Peric  | doctor  |            | yes     |
    And the administrator has booked these appointments
      | patient     | doctor     | time         |
      | Nina Kovac  | Ana Babic  | just started |
      | Marko Juric | Luka Peric | just started |
      | Marko Juric | Ana Babic  | in 3 weeks   |
    And doctors have written these medical records about them
      | patient     | doctor     | diagnosis           | signed |
      | Nina Kovac  | Ana Babic  | Common cold         | no     |
      | Marko Juric | Luka Peric | High blood pressure | yes    |

  @F-03.1
  Scenario: A patient books an appointment
    Why: patients make their own appointments, without calling the hospital.
    Fails when: the appointment is not stored, or belongs to another patient or doctor.

    When patient "Nina Kovac" books an appointment with doctor "Ana Babic" in 2 weeks
    Then the appointment of patient "Nina Kovac" with doctor "Ana Babic" has the status "Scheduled"

  @F-03.8
  Scenario: A patient cannot book an appointment for another patient
    Why: nobody but the hospital's staff may make appointments in another person's name.
    Fails when: the booking is accepted, or is refused but stored all the same.

    When patient "Nina Kovac" tries to book an appointment for patient "Marko Juric" with doctor "Ana Babic"
    Then the request is refused
    And no appointment was added for patient "Marko Juric"

  @F-03.1 @F-10.1
  Scenario Outline: A patient who asks for the appointments of another patient receives only their own
    Why: an appointment shows who is being treated and by which doctor.
    Fails when: Nina Kovac receives an appointment of Marko Juric.
    Nina Kovac is not refused: the server answers with the appointments of Nina Kovac. The row of the administrator
    shows that the appointments of Marko Juric are there.

    When <person> asks for the appointments of patient "Marko Juric"
    Then the list has all appointments of <owner> and no other

    Examples:
      | person                      | owner                 |
      | patient "Nina Kovac"        | patient "Nina Kovac"  |
      | administrator "Amelia Hart" | patient "Marko Juric" |

  @F-08.1 @F-08.2 @F-10.2 @F-16.4
  Scenario: A patient reads their own signed medical record
    Why: patients must know their diagnosis and the doctor who made it, and nobody else's.
    Fails when: the medical record is missing, names another doctor or diagnosis, or one of another patient is in the list.

    Given doctor "Ana Babic" has signed the medical record of patient "Nina Kovac"
    When patient "Nina Kovac" asks for the list of medical records
    Then the list has only the medical record of patient "Nina Kovac"
    And that medical record has the diagnosis "Common cold" of doctor "Ana Babic"

  @F-10.2
  Scenario Outline: Who may open the medical record of Marko Juric
    Why: a diagnosis is private. A doctor may read it after an appointment with the patient is booked.
    Fails when: Nina Kovac can open it, or doctor Ana Babic cannot.

    When <person> opens the medical record of patient "Marko Juric"
    Then the request is <answer>

    Examples:
      | person               | answer   |
      | doctor "Ana Babic"   | accepted |
      | patient "Nina Kovac" | refused  |

  @F-10.2
  Scenario: A patient cannot find out whether a medical record exists
    Why: knowing that a medical record exists already says something about somebody.
    Fails when: the answer differs from the one for the medical record of Marko Juric, which the scenario before this one
    shows: also only "refused", without an explanation.

    When patient "Nina Kovac" opens a medical record that does not exist
    Then the request is refused

  @F-09.1 @F-09.4
  Scenario: Every version of a medical record is kept
    Why: it must stay visible what was written before a change.
    Fails when: a version is missing or changed, or the order is wrong.

    Given doctor "Ana Babic" has changed the diagnosis of patient "Nina Kovac" to "Seasonal influenza"
    When doctor "Ana Babic" asks for the versions of the medical record of patient "Nina Kovac"
    Then the versions have these diagnoses
      | Common cold        |
      | Seasonal influenza |

  @F-09.5 @F-17.4 @F-17.6 @R-107
  Scenario Outline: Who may read the versions of a medical record
    Why: staff who treat the patient must see what was changed. Another department and the patient may not.
    Fails when: a person of the table is accepted instead of refused, or the other way round.
    The appointment with doctor Ana Babic makes Cardiology the department that treats Nina Kovac.

    Given nurse "Emily Carter" works in the "Cardiology" department
    And nurse "James Whitfield" works in the "General Medicine" department
    And doctor "Ana Babic" has changed the diagnosis of patient "Nina Kovac" to "Seasonal influenza"
    And doctor "Ana Babic" has signed the medical record of patient "Nina Kovac"
    And <person> has signed in
    When <person> asks for the versions of the medical record of patient "Nina Kovac"
    Then the request is <answer>

    Examples:
      | person                  | answer   |
      | nurse "Emily Carter"    | accepted |
      | nurse "James Whitfield" | refused  |
      | patient "Nina Kovac"    | refused  |

# "accepted" is the code 200 or 201 with the record asked for. "refused" is 403 without any explanation.
# The requests: POST and GET /api/Appointment (?patientId= for those of one patient), GET /api/MedicalRecord,
# GET and PUT /api/MedicalRecord/:id, GET /api/MedicalRecord/:id/history, POST /api/MedicalRecord/:id/sign. The medical
# record that does not exist has the number 2147483647.
# A patient may open their own signed medical record, so the refusal of its versions is about the versions.
# To repeat by hand: sign in to the web application as the person of the step, copy the bearer token from any /api request
# in the browser's network log, and send the request with that token.
# Preparing the people, as amelia.hart: register a patient record with a new email (POST /api/Patient) and create a
# Keycloak account with that same email (verified), the Patient role and a password; its first sign-in links it to the
# record (RISK_REGISTER Q-105). Create a Keycloak account with the Doctor role and sign in with it once, because a user's
# profile exists only after their first API call; create a doctor with the same email in the Cardiology department (POST
# /api/Doctor) and link the account (PUT /api/User/:id/link with its doctorId). The sample doctors keep their own links.
# A medical record needs an appointment that has started: book one a minute ahead (POST /api/Appointment) and write the
# record with its id once it has started (POST /api/MedicalRecord).
# Care team: RISK_REGISTER Q-139 and Q-140.
