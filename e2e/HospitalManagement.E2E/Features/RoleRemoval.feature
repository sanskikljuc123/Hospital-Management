@R-052 @F-01
Feature: Taking a role away from somebody who is signed in
  When the hospital takes a role away, the person can go on working for at most 5 minutes. Then the browser renews the
  sign-in, and the renewed one no longer has the role.

  @F-01.7
  Scenario: A nurse who loses the role can no longer see the patients once the sign-in is renewed
    Why: a person who no longer works as a nurse must not go on reading the data of patients.
    Fails when: the sign-in is good for longer than 5 minutes, or the renewed sign-in still has the role.

    Given a person with the role "Nurse" has signed in
    When the hospital takes the role "Nurse" away from that person
    Then the server still answers with the patients until the sign-in runs out after 5 minutes
    And after the sign-in is renewed, the server refuses to show the patients

# The sign-in is an access token of 5 minutes (accessTokenLifespan in the realm file). Nobody waits: the test renews the
# token itself with the refresh token, as frontend-web/src/auth/keycloak.ts does before a request once the token has run
# out. That the browser renews it is proven by SessionExpiry.feature, that the API refuses a token that has run out by
# TokenValidationTests. The request is GET /api/Patient: 200 with the old token, 403 with the renewed one.
