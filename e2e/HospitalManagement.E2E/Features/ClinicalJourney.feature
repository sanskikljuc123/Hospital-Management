@R-001 @R-002 @R-010 @R-011 @A-001
Feature: From booking an appointment to reading the medical record
  A patient books an appointment, a doctor writes a medical record about it, and the patient reads that record but
  nothing of another patient.
  Everybody signs in on the hospital's sign-in page and then sends requests straight to the server, without the pages.
  The brackets show the request and the code of the answer. PatientDataIsolation.feature checks the pages.
  The test creates Nina Kovac, Marko Juric, Ana Babic and Luka Peric. On the screen a random code follows their names,
  for example "Nina Kovac 4f2a91c0". Everybody else is always in the test system.
  Appointments can be booked only for the future, so one that "has just started" is booked for three seconds later, and
  the doctor writes the medical record as soon as it starts.

  Background:
    Given administrator Amelia Hart has signed in
    And administrator Amelia Hart has created a patient record for Nina Kovac
    And Nina Kovac has an account with the role "Patient"
    And the first sign-in of Nina Kovac has connected the account to the patient record
    And doctor Ana Babic has an account with the role "Doctor"
    And doctor Ana Babic has signed in once, so that the application knows the account
    And administrator Amelia Hart has added doctor Ana Babic to the list of doctors, in the "Cardiology" department
    And administrator Amelia Hart has connected the account of doctor Ana Babic to the entry in the list of doctors
    And doctor Luka Peric has an account with the role "Doctor"
    And doctor Luka Peric has signed in once, so that the application knows the account
    And administrator Amelia Hart has added doctor Luka Peric to the list of doctors, without a department
    And administrator Amelia Hart has connected the account of doctor Luka Peric to the entry in the list of doctors
    And administrator Amelia Hart has created a patient record for Marko Juric
    And administrator Amelia Hart has booked an appointment for Marko Juric with doctor Luka Peric that has just started
    And doctor Luka Peric has written a medical record about it with the diagnosis "High blood pressure"
    And doctor Luka Peric has signed the medical record of Marko Juric
    And administrator Amelia Hart has booked an appointment for Marko Juric with doctor Ana Babic in 3 weeks

  @F-03.1 @F-10.1
  Scenario: A patient sees only their own appointments, even when asking for another patient's
    Why: an appointment shows who is being treated and by which doctor.
    Fails when: Nina Kovac receives an appointment of Marko Juric, or does not receive the one just booked.
    Asking for another patient's appointments is not refused: the server answers with the patient's own.

    When Nina Kovac books an appointment with doctor Ana Babic in 2 weeks (POST /api/Appointment)
    And Nina Kovac asks for the list of appointments (GET /api/Appointment)
    Then the list has the appointment of Nina Kovac with doctor Ana Babic, with the status "Scheduled"
    And the list has no appointment of anybody but Nina Kovac
    When Nina Kovac asks for the appointments of Marko Juric (GET /api/Appointment?patientId=)
    Then the list has the appointment of Nina Kovac with doctor Ana Babic, with the status "Scheduled"
    And the list has no appointment of anybody but Nina Kovac
    When administrator Amelia Hart asks for the appointments of Marko Juric (GET /api/Appointment?patientId=)
    Then the list has exactly the two appointments of Marko Juric from the Background

  @F-03.8
  Scenario: A patient cannot book an appointment for another patient
    Why: nobody but the hospital's staff may make appointments in another person's name.
    Fails when: the booking is accepted, or is refused but stored all the same.

    When Nina Kovac tries to book an appointment for Marko Juric with doctor Ana Babic (POST /api/Appointment)
    Then Nina Kovac is refused, without any explanation in the answer (403)
    When administrator Amelia Hart asks for the appointments of Marko Juric (GET /api/Appointment?patientId=)
    Then the list has exactly the two appointments of Marko Juric from the Background

  @F-08.1 @F-08.2 @F-10.2 @F-16.4
  Scenario: A patient reads their own signed medical record and no medical record of another patient
    Why: a diagnosis is private, and it must name the doctor who made it.
    Fails when: Nina Kovac does not see the diagnosis, sees a medical record of Marko Juric, or can tell from the answer
    whether a medical record exists.
    Doctor Ana Babic may open the medical record of Marko Juric because Marko Juric has an appointment with doctor Ana Babic.

    Given administrator Amelia Hart has booked an appointment for Nina Kovac with doctor Ana Babic that has just started
    When doctor Ana Babic writes a medical record about it with the diagnosis "Seasonal influenza" (POST /api/MedicalRecord)
    Then doctor Ana Babic is the author of the medical record of Nina Kovac (GET /api/MedicalRecord/:id)
    When doctor Ana Babic signs the medical record of Nina Kovac (POST /api/MedicalRecord/:id/sign)
    And Nina Kovac asks for the list of medical records (GET /api/MedicalRecord)
    Then the list has the diagnosis "Seasonal influenza"
    And the list has no medical record of anybody but Nina Kovac
    When doctor Ana Babic opens the medical record of Marko Juric (GET /api/MedicalRecord/:id)
    Then doctor Ana Babic receives the medical record of Marko Juric (200)
    When Nina Kovac tries to open the medical record of Marko Juric (GET /api/MedicalRecord/:id)
    Then Nina Kovac is refused, without any explanation in the answer (403)
    When Nina Kovac tries to open a medical record that does not exist (GET /api/MedicalRecord/2147483647)
    Then Nina Kovac is refused, without any explanation in the answer (403)

  @F-09.1 @F-09.4 @F-09.5 @F-17.4 @F-17.6 @R-107
  Scenario: The versions of a medical record are kept for the department that treats the patient
    Why: staff who treat the patient must see what was changed. Another department and the patient may not.
    Fails when: a version is missing, or nurse James Whitfield or Nina Kovac can read the versions.
    An appointment with a doctor makes the department of that doctor one that treats the patient.
    A signed medical record can no longer be changed, so the diagnosis is changed before the signature.

    Given nurse Emily Carter works in the "Cardiology" department
    And nurse James Whitfield works in the "General Medicine" department
    And nurse Emily Carter has signed in
    And nurse James Whitfield has signed in
    And administrator Amelia Hart has booked an appointment for Nina Kovac with doctor Ana Babic that has just started
    And doctor Ana Babic has written a medical record about it with the diagnosis "Common cold"
    When doctor Ana Babic changes the diagnosis of Nina Kovac to "Seasonal influenza" (PUT /api/MedicalRecord/:id)
    And nurse Emily Carter asks for the versions of the medical record of Nina Kovac (GET /api/MedicalRecord/:id/history)
    Then nurse Emily Carter receives two versions, first "Common cold" and then "Seasonal influenza"
    When nurse James Whitfield asks for the versions of the medical record of Nina Kovac (GET /api/MedicalRecord/:id/history)
    Then nurse James Whitfield is refused, without any explanation in the answer (403)
    When doctor Ana Babic signs the medical record of Nina Kovac (POST /api/MedicalRecord/:id/sign)
    And Nina Kovac opens the medical record of Nina Kovac (GET /api/MedicalRecord/:id)
    Then Nina Kovac receives the medical record of Nina Kovac (200)
    When Nina Kovac asks for the versions of the medical record of Nina Kovac (GET /api/MedicalRecord/:id/history)
    Then Nina Kovac is refused, without any explanation in the answer (403)

# To repeat by hand: sign in to the web application as the person of the step, copy the bearer token from any /api request
# in the browser's network log, and send the request in brackets with that token.
# Preparing the people, as amelia.hart: register a patient record with a new email (POST /api/Patient) and create a
# Keycloak account with that same email (verified), the Patient role and a password; its first sign-in links it to the
# record (RISK_REGISTER Q-105). Create a Keycloak account with the Doctor role and sign in with it once, because a user's
# profile exists only after their first API call; create a doctor with the same email in the Cardiology department (POST
# /api/Doctor) and link the account (PUT /api/User/:id/link with its doctorId). The sample doctors keep their own links.
# A medical record needs an appointment that has started: book one a minute ahead (POST /api/Appointment) and write the
# record with its id once it has started (POST /api/MedicalRecord).
# Care team: RISK_REGISTER Q-139 and Q-140.
