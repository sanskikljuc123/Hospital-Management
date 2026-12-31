@R-181 @F-13
Feature: Working on after 15 minutes
  A sign-in is good for 15 minutes. The browser then renews it by itself, so the person can go on working. When the
  hospital has ended the sign-in in the meantime, the person must sign in again.
  Nobody waits 15 minutes: the test sets the clock of the browser forward.
  The administrator signs in with the test account amelia.hart.

  Background:
    Given the test records every request and every message box of the browser
    And the administrator has signed in
    And the administrator has added a service
    And the administrator has typed a new description of that service into its form on the Services page

  @F-13.1
  Scenario: After 15 minutes a change is saved without a new sign-in
    Why: a person who fills in a form slowly must not lose the work.
    Fails when: the change is not saved, or the person has to sign in again.

    Given 15 minutes have passed
    When the administrator clicks "Update Service"
    Then the typed description of the service is stored
    And the administrator is still on the Services page
    And the browser renewed the sign-in once and then saved once

  @F-13.2
  Scenario: After the hospital has ended the sign-in, nothing is saved or shown
    Why: ending a sign-in must stop a person who may no longer work with the data of the hospital.
    Fails when: the change is saved, the sign-in page is not shown, or it still shows the service.

    Given the sign-in of the administrator has been ended by the hospital
    And 15 minutes have passed
    When the administrator clicks "Update Service"
    Then the sign-in page is shown
    And the sign-in page shows neither the service nor the typed description
    And the old description of the service is still stored
    And the browser tried to renew the sign-in once and sent no change to the server
    And the renewal was refused because the sign-in had been ended

# The sign-in is an access token of 15 minutes (accessTokenLifespan in the realm file) that is renewed with a refresh token
# (frontend-web/src/auth/keycloak.ts, UI_TEST_DESIGN UI-ST-05 and UI-ST-06). Keycloak, the API and the tokens are real; only
# the browser's clock is moved. For the API the old token is therefore still valid, so the scenarios check which token the
# browser sends; that the API refuses an expired token is proven by TokenValidationTests. The save is PUT /api/Service/:id,
# answered with 200; the refused renewal is answered with 400 and "Session not active".
# The sign-in is ended in Keycloak by an administrator, not by its 30 idle minutes. After a refused renewal keycloak-js
# goes to the sign-in page too; what only the application does is hold back the save, so without its own redirect the second
# scenario fails on the save that is sent. Whether the typed text must survive the new sign-in is not decided (UI_TEST_DESIGN
# Q-e) and not checked.
# To repeat by hand: sign in as amelia.hart, open the developer tools on the Network tab, open a service's edit form and
# wait 15 minutes before you save. For the second scenario, end the session first in the Keycloak admin console (hospital
# realm, Sessions).
