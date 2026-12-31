@R-001 @R-002 @R-162
Feature: A patient's browser receives nothing of another patient
  A page can hide something that the browser has already received, so this test reads everything the server sends to
  the browser while a patient opens every page.

  Nina Kovac is the patient who signs in. Marko Juric is another patient, whose data Nina Kovac must not see, and has no
  account. Doctor Ana Babic treats Nina Kovac and has an appointment with Marko Juric. Doctor Luka Peric treats Marko Juric.
  An "account" is what a person signs in with. On the screen a random code follows these names, for example "Nina Kovac 4f2a91c0".
  An appointment that has "just started" is booked for three seconds later, because the past cannot be booked.
  The administrator signs in with the test account amelia.hart.
  PatientRegistry.feature checks what a patient receives who asks for the list of all patients.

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
      | Nina Kovac  | Ana Babic  | Seasonal influenza  | yes    |
      | Marko Juric | Luka Peric | High blood pressure | yes    |
    And these patients have been admitted to the hospital and discharged
      | patient     | doctor    | department |
      | Nina Kovac  | Ana Babic | Cardiology |
      | Marko Juric | Ana Babic | Cardiology |

  @F-10.7
  Scenario: Nothing of another patient reaches a patient's browser on any page
    Why: whoever can read what the browser received can read it all, also what the page does not show.
    Fails when: the server sends Nina Kovac the name, number, email address or diagnosis of Marko Juric, or a page or
    data is added that this test does not know.

    Given the administrator finds both appointments and the hospital stay of patient "Marko Juric" in the lists
    And patient "Nina Kovac" has signed in to the web application
    When patient "Nina Kovac" opens each of these pages from the menu
      | Page            | Data that the page asks the server for                                               |
      | Home            |                                                                                      |
      | Doctors List    | doctors, departments, services                                                       |
      | Services List   | services, departments                                                                |
      | Appointments    | own account, doctors, services, appointments                                         |
      | Admissions      | own account, hospital stays, departments                                             |
      | Medical Records | own account, medical records, requests for correction, appointments, hospital stays   |
    And patient "Nina Kovac" opens the Patients page by typing its address, because the menu has no link to it
    Then the menu showed patient "Nina Kovac" exactly the pages of the table
    And each page asked the server for exactly the data of the table
    And the Patients page asked the server for nothing
    And the answers have the name, number, email address and diagnosis of patient "Nina Kovac"
    And every patient name and patient number in the answers is that of patient "Nina Kovac"
    And no answer has the name, email address or diagnosis of patient "Marko Juric"

# The first step shows that the data of Marko Juric exists, and the answers with the data of Nina Kovac show that the search
# works, so finding nothing means something (assertion rule 21).
# The data and its request: own account GET /api/User/me, doctors GET /api/doctor, departments GET /api/Department, services
# GET /api/Service, appointments GET /api/Appointment, hospital stays GET /api/Admission, medical records GET
# /api/MedicalRecord, requests for correction GET /api/MedicalRecord/correction-requests; each is answered with 200.
# Only fetch and XHR answers carry data to the page (RISK_REGISTER Q-093). The patient's
# number is "patientId", the name "patientName" (UI_TEST_DESIGN UI-SEC-04; Patients page: UI-NEG-05).
# To repeat by hand: prepare the people, appointments and medical records as the end of ClinicalJourney.feature says, admit
# and discharge both patients (POST /api/Admission, then /api/Admission/:id/discharge), and note both patients' id, name and
# email address (GET /api/Patient/:id). Sign in as Nina Kovac with the browser's Network tab open, open each page, and read
# every "patientId" and "patientName" in the fetch/XHR responses; search them for the name, email address and diagnosis of
# Marko Juric.
