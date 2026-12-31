@R-023 @F-15.15 @F-02.19
Feature: Harmful code typed into a name, description or address is shown as text and never runs
  Somebody could type a piece of code instead of a name. If a page ran that code, the code could act as the person who
  looks at the page. Each text below would open a message box with its own number, so a failure shows which one ran.
  A random code goes in front of the names marked with "...", so the test always finds the records it created.
  The administrator signs in with the test account amelia.hart.

  Scenario: Code stored for a service, a doctor and a patient is shown exactly as typed
    Why: code that runs on the page of an administrator could steal the sign-in of that administrator.
    Fails when: one of the texts opens a message box, loads an image or contacts an unknown site, or is not shown as typed.

    Given the administrator has signed in
    And the administrator has added a service, a doctor and a patient with these texts
      | record  | field       | text                                         |
      | service | name        | ... <img src=x onerror=alert(1)>             |
      | service | description | ... <script>alert(2)</script>                |
      | doctor  | first name  | <img src=x onerror=alert(3)>                 |
      | doctor  | last name   | ... <script>alert(4)</script>                |
      | doctor  | address     | <img src=x onerror=alert(5)> 1 Test Street   |
      | patient | first name  | <img src=x onerror=alert(6)>                 |
      | patient | last name   | ... <script>alert(7)</script>                |
    And the server has stored each text exactly as typed
    And the test records every request and every message box of the browser
    And the test has recorded an image, an unknown site and a message box of its own
    When the administrator opens the Services, Doctors and Patients pages
    And the administrator clicks "View" next to each record
    Then each list and each "View" shows each text exactly as typed
    And the font of the page's text loads
    And no other image was loaded
    And no other unknown site was contacted
    And no other message box opened

# The image, the site and the message box of the test itself show that all three are recorded, so finding no other means
# something.
# Known sites are the web application, its server and the sign-in server; the application delivers its font itself, so the font
# must load without another site (UI_TEST_DESIGN UI-SEC-01, UI-SEC-06, RISK_REGISTER Q-200).
# To repeat by hand: as amelia.hart create the three records through the API with the texts above, "XSS" and a code of your
# own in place of "..."; the patient gets a service of its own. Open the developer tools on the Network tab, open the
# Services, Doctors and Patients pages by typing their addresses, and click View on each record.
