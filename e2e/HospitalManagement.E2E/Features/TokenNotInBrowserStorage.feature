@R-023 @F-13.5
Feature: The browser keeps the session's tokens in memory only
  keycloak-js keeps the access, refresh and ID tokens in memory (frontend-web/src/auth/keycloak.ts), so a script that
  got into the page finds none of them in the page's storage (R-023, UI_TEST_DESIGN UI-SEC-02). A failure names the
  store and the key only, never the token (BUSINESS_FLOWS §5).

  To repeat by hand: open the developer tools on the Network tab, sign in as amelia.hart, keep the answer of
  POST …/protocol/openid-connect/token, open the Doctors page by typing its address, and search Local Storage, Session
  Storage and Cookies of http://localhost:3000 for those tokens or any value that starts with "eyJ" and has two dots.

  Scenario: After sign-in, no token is in localStorage, sessionStorage or a cookie the page can read
    Given the browser's developer tools record the network log and every message box
    And "amelia.hart" has signed in to the web application through the Keycloak login page
    When the signed-in user opens the Doctors page by typing its address
    Then no access, refresh or ID token is in the page's localStorage, sessionStorage or document.cookie
    And a refresh token the test itself writes to each of the three is found there by the same check
