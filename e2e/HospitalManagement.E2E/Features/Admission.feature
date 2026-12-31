@R-157 @R-159 @R-101 @R-166 @R-167
Feature: A stay in hospital, from admission to discharge
  A nurse admits a patient, the staff write a medical record about the stay, and a doctor discharges the patient.
  Everything happens on the pages of the web application, done by the person each step names.
  The test creates Nina Kovac and Ana Babic. On the screen a random code follows their names, for example
  "Nina Kovac 4f2a91c0", so the test always finds the person it created. Everybody else is always in the test system.

  Background:
    Given administrator Amelia Hart has signed in
    And administrator Amelia Hart has created a patient record for Nina Kovac
    And Nina Kovac has an account with the role "Patient"
    And the first sign-in of Nina Kovac has connected the account to the patient record
    And doctor Ana Babic has an account with the role "Doctor"
    And doctor Ana Babic has signed in once, so that the application knows the account
    And administrator Amelia Hart has added doctor Ana Babic to the list of doctors, in the "Cardiology" department
    And administrator Amelia Hart has connected the account of doctor Ana Babic to the entry in the list of doctors

  @F-22.1 @F-22.7 @F-22.12 @F-22.20 @F-22.22
  Scenario: A patient sees what was written about their hospital stay only after a doctor has signed it
    Why: an unsigned medical record may still be wrong or incomplete.
    Fails when: Nina Kovac sees the unsigned medical record, does not see the signed one, or learns which nurse measured
    the pulse.
    A medical record with the status "Draft" has not been signed by a doctor yet.

    Given nurse Emily Carter has signed in to the web application
    When nurse Emily Carter admits Nina Kovac to the hospital on the Admissions page with
      | Department         | Cardiology       |
      | Responsible doctor | doctor Ana Babic |
      | Type               | Emergency        |
    And nurse Emily Carter records a pulse of 72 bpm about that stay of Nina Kovac on the Medical Records page
    Then the Medical Records page shows nurse Emily Carter one medical record of Nina Kovac with
      | Written about | the hospital stay |
      | Doctor        | doctor Ana Babic  |
      | Status        | Draft             |
      | Diagnosis     | none              |
      | Pulse         | 72 bpm            |

    When Nina Kovac signs in to the web application
    And Nina Kovac opens the Medical Records page
    Then the Medical Records page shows Nina Kovac no medical record

    When doctor Ana Babic signs in to the web application
    And doctor Ana Babic opens the medical records of Nina Kovac on the Medical Records page
    Then the history of the medical record tells doctor Ana Babic that nurse Emily Carter wrote in it
    When doctor Ana Babic adds the diagnosis "Seasonal influenza" to the medical record
    And doctor Ana Babic signs the medical record

    When Nina Kovac signs in to the web application again
    And Nina Kovac opens the Medical Records page
    Then the Medical Records page shows Nina Kovac one medical record of Nina Kovac with
      | Written about | the hospital stay          |
      | Doctor        | doctor Ana Babic           |
      | Status        | Signed by doctor Ana Babic |
      | Diagnosis     | Seasonal influenza         |
      | Pulse         | 72 bpm                     |
    And nothing that Nina Kovac received on the Medical Records page names nurse Emily Carter

  @F-22.1 @F-22.11 @F-22.18 @F-22.20 @F-22.21
  Scenario: A hospital stay ends only when a doctor confirms the discharge
    Why: closing the discharge window by mistake must not send a patient home, and a patient must see the state of the
    stay but not change it.
    Fails when: the stay ends without a confirmation or stays open after it, or Nina Kovac is offered a button.

    Given nurse Emily Carter has signed in to the web application
    When nurse Emily Carter admits Nina Kovac to the hospital on the Admissions page with
      | Department         | Cardiology       |
      | Responsible doctor | doctor Ana Babic |
      | Type               | Emergency        |
    And nurse Emily Carter opens the Admissions page
    Then the Admissions page shows nurse Emily Carter one stay of Nina Kovac with
      | Department         | Cardiology       |
      | Responsible doctor | doctor Ana Babic |
      | Type               | Emergency        |
      | Status             | Open             |
      | Admitted           | a date and time  |
      | Discharged         | not yet          |

    When Nina Kovac signs in to the web application
    And Nina Kovac opens the Admissions page
    Then the Admissions page shows Nina Kovac one stay of Nina Kovac with
      | Department         | Cardiology       |
      | Responsible doctor | doctor Ana Babic |
      | Type               | Emergency        |
      | Status             | Open             |
      | Admitted           | a date and time  |
      | Discharged         | not yet          |
    And the Admissions page offers Nina Kovac no button

    When doctor Ana Babic signs in to the web application
    And doctor Ana Babic opens the Admissions page
    And doctor Ana Babic opens the discharge window of Nina Kovac with the Enter key
    And doctor Ana Babic closes the discharge window with the Escape key
    Then the keyboard is back on the button that opened the discharge window
    When doctor Ana Babic opens the Admissions page
    Then the status of the stay of Nina Kovac is still "Open"

    When doctor Ana Babic discharges Nina Kovac and confirms it in the discharge window
    And Nina Kovac signs in to the web application again
    And Nina Kovac opens the Admissions page
    Then the Admissions page shows Nina Kovac one stay of Nina Kovac with
      | Department         | Cardiology       |
      | Responsible doctor | doctor Ana Babic |
      | Type               | Emergency        |
      | Status             | Discharged       |
      | Admitted           | a date and time  |
      | Discharged         | a date and time  |

# To repeat by hand: prepare the people as the header of ClinicalJourney.feature says, then follow the steps, signing out
# between the people. Everything is reached from the menu.
