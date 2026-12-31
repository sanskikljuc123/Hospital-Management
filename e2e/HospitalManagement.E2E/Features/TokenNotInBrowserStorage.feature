@R-023 @F-13.5
Feature: The browser does not store the sign-in
  While a person is signed in, the browser holds secret keys that prove who the person is. They are kept only in the
  memory of the open page, not in the browser's storage or in a cookie, where harmful code could look for them.
  The administrator signs in with the test account amelia.hart.

  Scenario: No key of the sign-in is in the browser's storage or in a cookie
    Why: whoever gets a key can act as the administrator until it expires.
    Fails when: one of the keys is found in the storage or in a cookie.

    Given the test records every request and every message box of the browser
    And the administrator has signed in to the web application
    And the test has put a key into the storage and into a cookie, found it there and removed it
    When the administrator opens the Doctors page
    Then no key of the sign-in is in the browser's storage or in a cookie

# The keys are the access, refresh and ID tokens; the storage is localStorage and sessionStorage, the cookies those in
# document.cookie (frontend-web/src/auth/keycloak.ts, UI_TEST_DESIGN UI-SEC-02). A failure names the store and the
# entry only, never the token (BUSINESS_FLOWS §5).
# To repeat by hand: open the developer tools on the Network tab, sign in as amelia.hart, keep the answer of
# POST …/protocol/openid-connect/token, open the Doctors page by typing its address, and search Local Storage, Session
# Storage and Cookies of http://localhost:3000 for those tokens or any value that starts with "eyJ" and has two dots.
