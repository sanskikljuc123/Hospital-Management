@R-037 @F-15.16
Feature: The Services page shows every service, however many there are
  The administrator signs in with the test account amelia.hart.

  Scenario: All 500 services are in one list, and the last one can be reached
    Why: a service that is not in the list cannot be found, chosen or changed.
    Fails when: a service is missing, the list is cut into pages, scrolling does not reach the last service, or the page freezes.

    Given the administrator has signed in
    And the administrator has added 500 services, numbered from 001
    When the administrator opens the long list on the Services page
    Then the list appears within 10 seconds
    And the list shows all 500 services on one page
    And scrolling with the mouse wheel reaches service number 500

# The limit of 10 seconds is wide on purpose: it catches a page that freezes, not a small slowdown (UI_TEST_DESIGN UI-BND-09,
# RISK_REGISTER Q-199). The time is also written to the test output. Service number 500 is not on the screen before the scrolling.
# To repeat by hand: as amelia.hart create 500 services "E2E bulk <code> 001" … "E2E bulk <code> 500" with POST /api/Service,
# open the Services page by typing its address and scroll the list to the end with the mouse wheel.
