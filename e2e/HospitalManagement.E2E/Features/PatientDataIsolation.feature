@R-001 @R-002 @R-162
Feature: A patient's browser receives nothing of another patient
  A page can hide something that the browser has already received, so this test reads everything the server sends to
  the browser while a patient opens every page.
  The test creates Nina Kovac, Marko Juric, Ana Babic and Luka Peric. On the screen a random code follows their names,
  for example "Nina Kovac 4f2a91c0". Everybody else is always in the test system.
  An appointment that "has just started" is booked for three seconds later, because the past cannot be booked.
  Whether a patient can open the patient record of another patient is checked by PatientRegistry.feature.

  Background:
    Given administrator Amelia Hart has signed in
    And administrator Amelia Hart has created a patient record for Nina Kovac
    And Nina Kovac has an account with the role "Patient"
    And the first sign-in of Nina Kovac has connected the account to the patient record
    And doctor Ana Babic has an account with the role "Doctor"
    And doctor Ana Babic has signed in once, so that the application knows the account
    And administrator Amelia Hart has added doctor Ana Babic to the list of doctors, in the "Cardiology" department
    And administrator Amelia Hart has connected the account of doctor Ana Babic to the entry in the list of doctors
    And administrator Amelia Hart has booked an appointment for Nina Kovac with doctor Ana Babic that has just started
    And doctor Ana Babic has written a medical record about it with the diagnosis "Seasonal influenza"
    And doctor Ana Babic has signed the medical record of Nina Kovac
    And doctor Luka Peric has an account with the role "Doctor"
    And doctor Luka Peric has signed in once, so that the application knows the account
    And administrator Amelia Hart has added doctor Luka Peric to the list of doctors, without a department
    And administrator Amelia Hart has connected the account of doctor Luka Peric to the entry in the list of doctors
    And administrator Amelia Hart has created a patient record for Marko Juric
    And administrator Amelia Hart has booked an appointment for Marko Juric with doctor Luka Peric that has just started
    And doctor Luka Peric has written a medical record about it with the diagnosis "High blood pressure"
    And doctor Luka Peric has signed the medical record of Marko Juric
    And administrator Amelia Hart has booked an appointment for Marko Juric with doctor Ana Babic in 3 weeks
    And doctor Ana Babic has admitted Marko Juric to the "Cardiology" department and discharged Marko Juric at once
    And doctor Ana Babic has admitted Nina Kovac to the "Cardiology" department and discharged Nina Kovac at once

  @F-10.7
  Scenario: Nothing of another patient reaches a patient's browser on any page
    Why: whoever can read what the browser received can read it all, also what the page does not show.
    Fails when: the server sends Nina Kovac the name, number, email address or diagnosis of Marko Juric, or a page or a
    request is added that this test does not know.

    When Nina Kovac signs in to the web application
    And Nina Kovac opens each of these pages from the menu and waits for the answers to its requests
      | Page            | Requests that the page sends                                                                                                   |
      | Home            |                                                                                                                                |
      | Doctors List    | GET /api/doctor, GET /api/Department, GET /api/Service                                                                         |
      | Services List   | GET /api/Service, GET /api/Department                                                                                          |
      | Appointments    | GET /api/User/me, GET /api/doctor, GET /api/Service, GET /api/Appointment                                                      |
      | Admissions      | GET /api/User/me, GET /api/Admission, GET /api/Department                                                                      |
      | Medical Records | GET /api/User/me, GET /api/MedicalRecord, GET /api/MedicalRecord/correction-requests, GET /api/Appointment, GET /api/Admission |
    And Nina Kovac opens the Patients page by typing its address, because the menu has no link to it
    Then the menu showed Nina Kovac exactly the pages of the table, in that order
    And each page sent exactly the requests of the table, and each was answered (200)
    And the Patients page sent no request
    And the answers have the name, number, email address and diagnosis of Nina Kovac, so a search of them works
    And every patient name and patient number in the answers is that of Nina Kovac
    And no answer has the name, email address or diagnosis of Marko Juric

    When administrator Amelia Hart asks for the appointments of Marko Juric (GET /api/Appointment?patientId=)
    Then the list has exactly the two appointments of Marko Juric from the Background
    When administrator Amelia Hart asks for the list of hospital stays (GET /api/Admission)
    Then the list has the hospital stay of Marko Juric

# The last four steps show that the appointments and the stay of Marko Juric exist, so their absence from the answers
# means something (assertion rule 21). Only fetch and XHR answers carry data to the page (RISK_REGISTER Q-093). The patient's
# number is "patientId", the name "patientName" (UI_TEST_DESIGN UI-SEC-04; Patients page: UI-NEG-05).
# To repeat by hand: prepare the people, appointments and medical records as the end of ClinicalJourney.feature says, admit
# and discharge both patients (POST /api/Admission, then /api/Admission/:id/discharge), and note both patients' id, name and
# email address (GET /api/Patient/:id). Sign in as Nina Kovac with the browser's Network tab open, open each page, and read
# every "patientId" and "patientName" in the fetch/XHR responses; search them for the name, email address and diagnosis of
# Marko Juric.
