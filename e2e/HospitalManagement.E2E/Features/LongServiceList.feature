@R-037 @F-15.16
Feature: The Services page lists every service in one table
  The API returns every service in one answer (R-037) and the page shows them all, without pages, in a table that
  scrolls. The time the page takes is written to the test output; no limit is set yet (UI_TEST_DESIGN UI-BND-09).
  The services are synthetic and deleted after the scenario (BUSINESS_FLOWS §4).

  To repeat by hand: as amelia.hart create 500 services "E2E bulk <tag> 001" … "E2E bulk <tag> 500" with
  POST /api/Service, open the Services page by typing its address and scroll the table to the end with the mouse wheel.

  Background:
    Given the administrator has signed in to the web application through the Keycloak login page

  Scenario: With 500 services the Services page shows all of them in one table, and scrolling reaches the last
    Given 500 services created through the API, numbered from 001
    When the administrator opens the Services page by typing its address
    Then the table shows all 500 services, without pages
    And scrolling the table with the mouse wheel brings the service numbered 500 into view
