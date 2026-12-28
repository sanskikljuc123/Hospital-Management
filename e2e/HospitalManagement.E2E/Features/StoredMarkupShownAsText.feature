@R-023 @F-15.15 @F-02.19
Feature: Names, descriptions and addresses that hold HTML or script are shown as text
  A value that holds HTML or script is shown as it was typed and never runs, so it cannot read the session's token
  (R-023, UI_TEST_DESIGN UI-SEC-01). Each payload calls alert with its own number, so a failure names the field.
  Data is synthetic and created for the scenario (BUSINESS_FLOWS §4).

  To repeat by hand: as amelia.hart create through the API a service named "XSS <tag> <img src=x onerror=alert(1)>"
  with the description "XSS <tag> <script>alert(2)</script>"; a doctor with that service, first name
  "<img src=x onerror=alert(3)>", last name "XSS <tag> <script>alert(4)</script>" and address
  "<img src=x onerror=alert(5)> 1 Test Street"; and a patient on a service of its own with first name
  "<img src=x onerror=alert(6)>" and last name "XSS <tag> <script>alert(7)</script>". Open the developer tools on the
  Network tab, open the Services, Doctors and Patients pages by typing their addresses, and click View on each record.

  Background:
    Given the administrator has signed in to the web application through the Keycloak login page

  Scenario: A service, a doctor and a patient whose text holds HTML and script are shown as typed, and nothing runs
    Given a service, a doctor with that service and a patient whose text fields hold HTML and script, stored by the API as typed
    And the browser's developer tools record the network log and every message box
    When the administrator opens the Services, Doctors and Patients pages by typing their addresses and clicks View on each record
    Then the browser loaded no image and called no site but the web application, the API, Keycloak and the app's font stylesheet
    And no message box opened
    And each list and each View shows every one of these values exactly as typed
