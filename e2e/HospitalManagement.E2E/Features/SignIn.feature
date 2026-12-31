@R-006 @R-015 @F-13
Feature: Signing in to the hospital web application
  Staff and patients sign in on the hospital's sign-in page. Only people with a role in the hospital get in.
  An "account" is what a person signs in with. The table of the first scenario names the test account of each role.

  Scenario Outline: Each role signs in and sees their own name
    Why: staff and patients must get in, and see that they are not using somebody else's account.
    Fails when: a role cannot sign in, or sees another name.

    Given the <role> has opened the web application
    And the sign-in page is shown
    When the <role> signs in with the user name "<user name>"
    Then the application shows the name "<name>"

    Examples:
      | role          | user name      | name           |
      | administrator | amelia.hart    | Amelia Hart    |
      | doctor        | oliver.bennett | Oliver Bennett |
      | nurse         | emily.carter   | Emily Carter   |
      | patient       | lucy.fletcher  | Lucy Fletcher  |

  @R-043
  Scenario: The sign-in page does not offer to reset a password
    Why: the hospital sends no emails yet, so the person would wait for one that never comes.
    Fails when: the sign-in page has a link "Forgot Password".

    When the patient opens the web application
    Then the sign-in page is shown
    And the sign-in page has no "Forgot Password" link

  @F-01.6 @R-024
  Scenario: An account without a role in the hospital is not let in
    Why: not everybody with an account works or is treated in the hospital.
    Fails when: the application opens for the account, or the server answers its requests.

    Given an account without a role in the hospital
    When a person signs in with that account
    Then the application shows "No access"
    And the server refuses the requests of that account

  @F-13.3
  Scenario: After signing out, the web application asks for the password again
    Why: the next person at the same computer must not get in with the account of the nurse.
    Fails when: the web application opens without the sign-in page.

    Given the nurse has signed in to the web application
    When the nurse signs out
    And the nurse opens the web application
    Then the sign-in page is shown

  @R-008 @F-01.1 @F-01.9
  Scenario: The first sign-in of a patient connects the account to the patient
    Why: without the connection patients see none of their own data, and a wrong one shows them somebody else's.
    Fails when: the account is not connected, is connected to another patient, or the connection is not in the audit log.
    The other features prepare their patients the same way in one step, "has registered these people".

    Given the administrator has registered these people
      | name       | role    | department | account |
      | Nina Kovac | patient |            | no      |
    And patient "Nina Kovac" has an account with the same email address
    When patient "Nina Kovac" signs in for the first time
    Then the account is connected to the patient "Nina Kovac"
    And the audit log has "User.Provisioned", "User.Login" and "User.AutoLinked" once each for the account

# The sign-in page is Keycloak's, realm "hospital" (Authorization Code + PKCE). The other sample accounts are checked in the
# realm file by SampleDataSeedTests, without a browser. The server's refusal is 403 for GET /api/User/me.
# To repeat by hand: the web application is at http://localhost:3000. For the account without a role, create a user in the
# Keycloak admin console (hospital realm) with a password and no realm role, and delete it afterwards.
