@R-006 @R-015 @F-13
Feature: Signing in to the hospital web application
  Staff and patients sign in on the Keycloak login page of the hospital realm (Authorization Code + PKCE).
  The application shows only to users with a hospital role, and signing out ends the Keycloak session.

  To repeat a scenario by hand: the web application is at http://localhost:3000 and redirects to Keycloak. For the
  account without a hospital role, create a user in the Keycloak admin console (hospital realm) with a password and
  no realm role, and delete it afterwards.

  Scenario Outline: One sample account of each role signs in and sees their own name
    The other four sample accounts are checked in the realm file by SampleDataSeedTests, without a browser.

    Given I open the web application
    Then I am asked to sign in on the Keycloak page
    When I sign in as "<user>"
    Then the application shows "<name>" as the signed-in user

    Examples:
      | user           | name           |
      | amelia.hart    | Amelia Hart    |
      | oliver.bennett | Oliver Bennett |
      | emily.carter   | Emily Carter   |
      | lucy.fletcher  | Lucy Fletcher  |

  @R-043
  Scenario: The sign-in page offers no password reset while no mail server is configured
    Given I open the web application
    Then I am asked to sign in on the Keycloak page
    And the sign-in page offers no "Forgot Password" link

  @F-01.6 @R-024
  Scenario: An account without a hospital role is not let in
    Given a Keycloak account without a hospital role
    When that account signs in to the web application
    Then the application shows "No access"
    And GET /api/User/me with that account's token is refused with 403

  @F-01.7 @R-052
  Scenario: A role taken away in Keycloak ends with the access token, after at most five minutes
    Nobody waits: the test renews the token itself, as the application does before a request once the token has run out.
    That the API refuses a token that has run out is proven by TokenValidationTests.

    Given the browser's developer tools record the network log and every message box
    And a Keycloak account with the role "Nurse" that has signed in to the web application
    When the role "Nurse" is taken away from that account in Keycloak
    Then GET /api/Patient with the access token from before is still answered with 200, and that token lasts 5 minutes
    And GET /api/Patient with a renewed access token is refused with 403

  @F-13.3
  Scenario: Signing out ends the session
    Given I am signed in as "emily.carter"
    When I sign out
    Then I am asked to sign in on the Keycloak page
    When I open the web application
    Then I am asked to sign in on the Keycloak page
