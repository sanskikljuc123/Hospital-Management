@R-157 @R-159 @R-101 @R-166 @R-167
Feature: A stay in hospital, from admission to discharge
  A nurse admits a patient, the staff write a medical record about the stay, and a doctor discharges the patient.
  Everything happens on the pages of the web application, done by the person each step names.

  Nina Kovac is the patient, doctor Ana Babic is the doctor of the stay, and nurse Emily Carter works in the same
  department. An "account" is what a person signs in with. On the screen a random code follows the names in the table
  below, for example "Nina Kovac 4f2a91c0", so the test always finds the person it created.
  The administrator signs in with the test account amelia.hart, nurse Emily Carter with emily.carter.

  Background:
    Given the administrator has registered these people
      | name       | role    | department | account |
      | Nina Kovac | patient |            | yes     |
      | Ana Babic  | doctor  | Cardiology | yes     |

  @F-22.1 @F-22.7 @F-22.12 @F-22.20 @F-22.22
  Scenario: A patient sees what was written about their hospital stay only after a doctor has signed it
    Why: an unsigned medical record may still be wrong or incomplete.
    Fails when: Nina Kovac sees the unsigned medical record, does not see the signed one, or learns which nurse measured
    the pulse.
    A medical record with the status "Draft" has not been signed by a doctor yet.
    This scenario is longer than the others because each part continues the one before.

    Given nurse "Emily Carter" has signed in to the web application
    When nurse "Emily Carter" admits patient "Nina Kovac" to the hospital on the Admissions page with
      | Department         | Cardiology       |
      | Responsible doctor | Ana Babic        |
      | Type               | Emergency        |
    And nurse "Emily Carter" records a pulse of 72 bpm about that stay of patient "Nina Kovac" on the Medical Records page
    Then the Medical Records page shows nurse "Emily Carter" one medical record of patient "Nina Kovac" with
      | Written about | the hospital stay |
      | Doctor        | Ana Babic         |
      | Status        | Draft             |
      | Diagnosis     | none              |
      | Pulse         | 72 bpm            |

    When patient "Nina Kovac" signs in to the web application
    And patient "Nina Kovac" opens the Medical Records page
    Then the Medical Records page shows patient "Nina Kovac" no medical record

    When doctor "Ana Babic" signs in to the web application
    And doctor "Ana Babic" opens the medical records of patient "Nina Kovac" on the Medical Records page
    Then the history of the medical record tells doctor "Ana Babic" that nurse "Emily Carter" wrote in it
    When doctor "Ana Babic" adds the diagnosis "Seasonal influenza" to the medical record
    And doctor "Ana Babic" signs the medical record

    When patient "Nina Kovac" signs in to the web application again
    And patient "Nina Kovac" opens the Medical Records page
    Then the Medical Records page shows patient "Nina Kovac" one medical record of patient "Nina Kovac" with
      | Written about | the hospital stay          |
      | Doctor        | Ana Babic                  |
      | Status        | Signed by Ana Babic        |
      | Diagnosis     | Seasonal influenza         |
      | Pulse         | 72 bpm                     |
    And nothing that patient "Nina Kovac" received on the Medical Records page names nurse "Emily Carter"

  @F-22.1 @F-22.18
  Scenario: The Admissions page shows a new hospital stay to the nurse
    Why: the staff must see who is in the hospital, in which department and with which doctor.
    Fails when: the stay is missing or shows something else than the nurse chose.

    Given nurse "Emily Carter" has signed in to the web application
    When nurse "Emily Carter" admits patient "Nina Kovac" to the hospital on the Admissions page with
      | Department         | Cardiology       |
      | Responsible doctor | Ana Babic        |
      | Type               | Emergency        |
    And nurse "Emily Carter" opens the Admissions page
    Then the Admissions page shows nurse "Emily Carter" one stay of patient "Nina Kovac" with
      | Department         | Cardiology       |
      | Responsible doctor | Ana Babic        |
      | Type               | Emergency        |
      | Status             | Open             |
      | Admitted           | a date and time  |
      | Discharged         | not yet          |

  Rule: A hospital stay ends only when a doctor confirms the discharge

    Background:
      Given nurse "Emily Carter" has signed in to the web application
      And nurse "Emily Carter" has admitted patient "Nina Kovac" to the hospital on the Admissions page with
        | Department         | Cardiology       |
        | Responsible doctor | Ana Babic        |
        | Type               | Emergency        |

    @F-22.18 @F-22.21
    Scenario: A patient sees their own hospital stay but cannot change it
      Why: patients may know the state of their stay, but only a doctor decides when it ends.
      Fails when: Nina Kovac does not see the stay, or is offered a button.

      Given patient "Nina Kovac" has signed in to the web application
      When patient "Nina Kovac" opens the Admissions page
      Then the Admissions page shows patient "Nina Kovac" one stay of patient "Nina Kovac" with
        | Department         | Cardiology       |
        | Responsible doctor | Ana Babic        |
        | Type               | Emergency        |
        | Status             | Open             |
        | Admitted           | a date and time  |
        | Discharged         | not yet          |
      And the Admissions page offers patient "Nina Kovac" no button

    @F-22.20
    Scenario: Closing the discharge window does not end the hospital stay
      Why: closing the window by mistake must not send a patient home.
      Fails when: the stay is over, or a person who works with the keyboard does not get back to where they were.

      Given doctor "Ana Babic" has signed in to the web application
      And doctor "Ana Babic" has opened the discharge window of patient "Nina Kovac" on the Admissions page with the Enter key
      When doctor "Ana Babic" closes the discharge window with the Escape key
      Then the keyboard is back on the button that opened the discharge window
      And the stay of patient "Nina Kovac" is still "Open" when the page is opened again

    @F-22.11 @F-22.20
    Scenario: A hospital stay ends when a doctor confirms the discharge
      Why: the patient and the staff must see that the stay is over, and since when.
      Fails when: the stay is still open after the discharge, or has no end.

      Given doctor "Ana Babic" has signed in to the web application
      When doctor "Ana Babic" clicks the discharge button of patient "Nina Kovac" on the Admissions page
      And doctor "Ana Babic" confirms the discharge
      And patient "Nina Kovac" signs in to the web application
      And patient "Nina Kovac" opens the Admissions page
      Then the Admissions page shows patient "Nina Kovac" one stay of patient "Nina Kovac" with
        | Department         | Cardiology       |
        | Responsible doctor | Ana Babic        |
        | Type               | Emergency        |
        | Status             | Discharged       |
        | Admitted           | a date and time  |
        | Discharged         | a date and time  |

# To repeat by hand: prepare the people as the end of ClinicalJourney.feature says, then follow the steps, signing out
# between the people. Everything is reached from the menu.
