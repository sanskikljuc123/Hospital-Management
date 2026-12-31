@R-006 @F-13
Feature: Working past the end of the sign-in
  An access token lasts 15 minutes (accessTokenLifespan in the realm file). After that the web application gets a new one
  from Keycloak without the user noticing, as long as the Keycloak session lives; when it has ended, the user is sent
  to the sign-in page (frontend-web/src/auth/keycloak.ts, UI_TEST_DESIGN UI-ST-05 and UI-ST-06).

  Nobody waits 15 minutes: the test moves the browser's clock forward, and Keycloak, the API and the tokens are real. For
  the API the old token is therefore still valid, so the scenarios check which token the browser sends; that the API refuses
  an expired token is proven by TokenValidationTests. The session is ended by an administrator, not by its 30 idle
  minutes. After a refused renewal keycloak-js redirects to the sign-in page too; what only the application does is hold
  back the save, so without its own redirect the second scenario fails on the save that is sent. Whether the typed input must survive the new sign-in is not decided (UI_TEST_DESIGN Q-e) and not checked.

  To repeat by hand: sign in as amelia.hart, open the developer tools on the Network tab, open a service's edit form and
  wait 15 minutes before you save. For the second scenario, end the session first in the Keycloak admin console (hospital
  realm, Sessions).

  Background:
    Given the browser's developer tools record the network log and every message box
    And the administrator has signed in to the web application through the Keycloak login page
    And a service with a department
    And the administrator has opened that service's edit form and typed a new description

  @F-13.1
  Scenario: Saving after the access token's lifetime renews it silently
    When the access token's lifetime has passed on the browser's clock
    And the administrator clicks "Update Service" and the API answers
    Then the browser first exchanged its refresh token for a new access token, once, and then sent one save with the new token
    And the save was answered with 200 and the browser never left the page
    And GET /api/Service/:id shows the typed description

  @F-13.2
  Scenario: Saving after the session has ended leads to the sign-in page and saves nothing
    Given an administrator of Keycloak has ended the browser's session
    When the access token's lifetime has passed on the browser's clock
    And the administrator clicks "Update Service"
    Then I am asked to sign in on the Keycloak page
    And Keycloak refused the one refresh with 400 and the browser sent nothing to the API
    And Keycloak's reason for that refresh token is "Session not active"
    And the sign-in page shows neither the service nor the typed description
    And GET /api/Service/:id shows the description from before the edit
