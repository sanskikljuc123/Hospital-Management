"""Tests for scripts/check_config.py (gate G4 k). Run: python3 -m unittest discover -s scripts/tests

Risk: R-027, R-029, R-040, R-043, R-082
"""
import json
import pathlib
import sys
import tempfile
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent.parent))
import check_config  # noqa: E402

SHA = "@" + "a" * 40
DIGEST = "@sha256:" + "b" * 64
COMPOSE = f"""services:
  api:
    image: example/api:1{DIGEST}
    environment:
      ASPNETCORE_ENVIRONMENT: Production
      Database__SeedOnStartup: "false"
      Swagger__Enabled: "false"
"""
NAME = "keycloak/realms/Realm.json"
PROVIDER = "org.keycloak.userprofile.UserProfileProvider"  # a literal, not check_config.PROFILE (assertion rule 2)
OPEN = {"view": ["admin", "user"], "edit": ["admin", "user"]}
LOCKED_EMAIL = {"name": "email", "permissions": {"view": ["admin", "user"], "edit": ["admin"]}}


def profile_text(*attributes):
    return json.dumps({"attributes": [{"name": n, "permissions": OPEN} for n in ("username", "firstName", "lastName")] + list(attributes)})


def with_profile(realm, *texts):
    return {**realm, "components": {PROVIDER: [{"providerId": "declarative-user-profile", "config": {"kc.user.profile.config": list(texts)}}]}}


BARE_REALM = {"resetPasswordAllowed": False, "clients": [{"clientId": "hospital-web", "directAccessGrantsEnabled": False}]}
REALM = with_profile(BARE_REALM, profile_text(LOCKED_EMAIL))  # the fixed configuration: the email is locked for users (R-082)
MISSING = f"R-082 {NAME}: no user profile (org.keycloak.userprofile.UserProfileProvider), so Keycloak's default lets users change their own email"
UNREADABLE = f"R-082 {NAME}: the user profile (kc.user.profile.config) cannot be read as JSON with a list of attributes"
WORKFLOW = f"steps:\n  - uses: actions/checkout{SHA} # v7\n  - run: docker run zricethezav/gitleaks:v8{DIGEST}\n"


def repository(realm=None, compose=COMPOSE, workflow=WORKFLOW, dockerfile=f"FROM node:24{DIGEST}\n"):
    folder = tempfile.TemporaryDirectory()
    root = pathlib.Path(folder.name)
    (root / "keycloak" / "realms").mkdir(parents=True)
    (root / "keycloak" / "realms" / "Realm.json").write_text(json.dumps(realm or REALM), encoding="utf-8")
    (root / "docker-compose.yml").write_text(compose, encoding="utf-8")
    (root / ".github" / "workflows").mkdir(parents=True)
    (root / ".github" / "workflows" / "ci.yml").write_text(workflow, encoding="utf-8")
    (root / "scripts").mkdir()
    (root / "scripts" / "verify.sh").write_text("", encoding="utf-8")
    (root / "api").mkdir()
    (root / "api" / "Dockerfile").write_text(dockerfile, encoding="utf-8")
    return folder, root


class ConfigTests(unittest.TestCase):
    def check(self, **kwargs):
        folder, root = repository(**kwargs)
        with folder:
            return check_config.check(root)

    def test_the_fixed_configuration_passes(self):
        self.assertEqual(self.check(), [])

    def test_the_password_grant_on_a_client_fails(self):
        realm = {**REALM, "clients": [{"clientId": "hospital-web", "directAccessGrantsEnabled": True}]}
        self.assertEqual(self.check(realm=realm), [
            "R-027 keycloak/realms/Realm.json: client `hospital-web` allows the password grant (directAccessGrantsEnabled)"])

    # ---------- R-082: users see their email but cannot change it; no self-registration (Q-076, Q-084) ----------

    def test_a_realm_without_a_user_profile_fails(self):
        self.assertEqual(self.check(realm=BARE_REALM), [MISSING])
        self.assertEqual(self.check(realm={**BARE_REALM, "components": {PROVIDER: []}}), [MISSING])

    def test_an_unreadable_user_profile_fails(self):
        for texts in (["not json"], ["[]"], [json.dumps({"attributes": "email"})],
                      [json.dumps({"attributes": [{"name": "email", "permissions": "admin"}]})], []):
            with self.subTest(texts=texts):
                self.assertEqual(self.check(realm=with_profile(BARE_REALM, *texts)), [UNREADABLE])

    def test_two_user_profiles_fail(self):
        self.assertEqual(self.check(realm=with_profile(BARE_REALM, profile_text(LOCKED_EMAIL), profile_text(LOCKED_EMAIL))), [
            f"R-082 {NAME}: the user profile is declared 2 times (kc.user.profile.config); declare it once"])

    def test_a_profile_without_email_fails(self):
        self.assertEqual(self.check(realm=with_profile(BARE_REALM, profile_text())), [
            f"R-082 {NAME}: the user profile has no `email` attribute"])

    def test_a_profile_with_two_email_attributes_fails(self):
        self.assertEqual(self.check(realm=with_profile(BARE_REALM, profile_text(LOCKED_EMAIL, LOCKED_EMAIL))), [
            f"R-082 {NAME}: the user profile declares `email` 2 times; declare it once"])

    def test_email_editable_by_the_user_fails_in_any_letter_case(self):
        for user in ("user", "USER", "User"):
            with self.subTest(user=user):
                email = {"name": "email", "permissions": {"view": ["admin", "user"], "edit": ["admin", user]}}
                self.assertEqual(self.check(realm=with_profile(BARE_REALM, profile_text(email))), [
                    f"R-082 {NAME}: users may change their own email (`email` permissions.edit includes user); only admin may"])

    def test_email_hidden_from_the_user_fails(self):
        hidden = f"R-082 {NAME}: users cannot see their own email (`email` permissions.view lacks user)"
        for email in ({"name": "email", "permissions": {"view": ["admin"], "edit": ["admin"]}}, {"name": "email"}):
            with self.subTest(email=email):
                self.assertEqual(self.check(realm=with_profile(BARE_REALM, profile_text(email))), [hidden])

    def test_self_registration_fails_and_off_or_unset_passes(self):
        self.assertEqual(self.check(realm={**REALM, "registrationAllowed": True}), [
            f"R-082 {NAME}: self-registration is on (registrationAllowed), so a person can create an account with any email"])
        self.assertEqual(self.check(realm={**REALM, "registrationAllowed": False}), [])
        self.assertEqual(self.check(realm=REALM), [])  # unset: Keycloak's default is off

    def test_password_reset_without_smtp_fails_and_with_smtp_passes(self):
        self.assertEqual(self.check(realm={**REALM, "resetPasswordAllowed": True}), [
            "R-043 keycloak/realms/Realm.json: \"forgot password\" is on (resetPasswordAllowed) but no SMTP server is configured"])
        self.assertEqual(self.check(realm={**REALM, "resetPasswordAllowed": True, "smtpServer": {"host": "smtp.test"}}), [])

    def test_sample_data_or_swagger_in_the_production_compose_fails(self):
        self.assertEqual(self.check(compose=COMPOSE.replace('Swagger__Enabled: "false"', 'Swagger__Enabled: "true"')), [
            "R-029 docker-compose.yml: `Swagger__Enabled` must be set once, to \"false\" (found: ['true'])"])
        self.assertEqual(self.check(compose=COMPOSE.replace('      Database__SeedOnStartup: "false"\n', "")), [
            "R-029 docker-compose.yml: `Database__SeedOnStartup` must be set once, to \"false\" (found: not set)"])

    def test_development_mode_seeddata_or_a_list_style_setting_fails(self):
        self.assertEqual(self.check(compose=COMPOSE.replace("Production", "Development")), [
            "R-029 docker-compose.yml: `ASPNETCORE_ENVIRONMENT` must be set once, to \"Production\" (found: ['Development'])"])
        self.assertEqual(self.check(compose=COMPOSE + '    command: ["seeddata"]\n'), [
            "R-029 docker-compose.yml: passes `seeddata`, which seeds sample data at start-up (Program.cs)"])
        listed = COMPOSE.replace('      Swagger__Enabled: "false"\n', "") + "      - Swagger__Enabled=true\n"
        self.assertEqual(self.check(compose=listed), [
            "R-029 docker-compose.yml: `Swagger__Enabled` must be set once, to \"false\" (found: ['true'])"])

    def test_an_unpinned_image_or_action_fails(self):
        self.assertEqual(self.check(compose=COMPOSE.replace(DIGEST, "")), [
            "R-040 docker-compose.yml: `example/api:1` is not pinned to a digest"])
        self.assertEqual(self.check(dockerfile="FROM node:alpine\nFROM scratch\n"), [
            "R-040 api/Dockerfile: `node:alpine` is not pinned to a digest"])
        self.assertEqual(self.check(workflow=WORKFLOW.replace(SHA, "@v7")), [
            "R-040 .github/workflows/ci.yml: `actions/checkout@v7` is not pinned to a commit SHA"])

    def test_the_repository_passes(self):
        self.assertEqual(check_config.check(), [])


if __name__ == "__main__":
    unittest.main()
