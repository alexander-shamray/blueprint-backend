"""What a removed service takes out of the realm, in a made-up tree (ADR-447).

Run: cd tools/remove-service && py -3.14 -m unittest
"""

import json
import tempfile
import unittest
from pathlib import Path

import remove_service  # noqa: F401  first: it puts tools/new-service on sys.path
import realm_files
from new_service import Names

GONE = ["src/Services/Zulu"]


def account(client: str, *roles: str) -> dict:
    return {
        "username": f"service-account-{client}",
        "serviceAccountClientId": client,
        "clientRoles": {"commerce-api": list(roles)}
    }


class Tree(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name)

    def write(self, relative: str, text: str) -> None:
        path = self.root / relative
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(text, encoding="utf-8", newline="")


class RealmFilesTests(Tree):
    def setUp(self):
        super().setUp()
        self.realm = {
            "roles": {
                "realm": [{"name": "zulu:read"}],
                "client": {
                    "commerce-api": [{"name": f"{name}"} for name in ("zulu:read", "zulu:write", "yankee:read")]
                }
            },
            "clientScopeMappings": {
                "commerce-api": [{"client": "zulu-worker", "roles": ["yankee:read"]}],
                "account": [{"client": "console", "roles": ["view"]}]
            },
            "clients": [{"clientId": name} for name in ("web-bff", "zulu-worker", "zulu-worker-of-another")],
            "users": [
                {"username": "demo", "clientRoles": {"commerce-api": ["zulu:read", "yankee:read"]}},
                {"username": "buyer", "clientRoles": {"commerce-api": ["zulu:write"]}},
                {"username": "zulu", "clientRoles": {"commerce-api": ["zulu:write"]}},
                account("zulu-worker", "yankee:read")]
        }
        self.write("src/Services/Zulu/P.cs", '    // "yankee:read"\n    A = "zulu:read";\n    B = "zulu:write";\n')
        self.write("src/Services/Yankee/P.cs", '    A = "yankee:read";\n    // No "zulu:read" here.\n')

    def left(self, updated: dict[str, str] | None = None) -> dict:
        self.write(realm_files.REALM, json.dumps(self.realm, indent=2).replace("\n", "\r\n") + "\r\n")
        self.edits = realm_files.without_realm(self.root, Names("Zulu"), GONE, updated or {})
        return json.loads(self.edits[realm_files.REALM])

    @staticmethod
    def vocabulary(realm: dict) -> list[str]:
        return [role["name"] for role in realm["roles"]["client"]["commerce-api"]]

    def test_the_roles_the_client_its_account_and_the_login_go_and_nothing_else_does(self):
        realm = self.left()

        self.assertEqual(self.vocabulary(realm), ["yankee:read"])
        self.assertEqual(realm["roles"]["realm"], self.realm["roles"]["realm"])
        self.assertEqual([c["clientId"] for c in realm["clients"]], ["web-bff", "zulu-worker-of-another"])
        self.assertEqual(realm["clientScopeMappings"], {"account": [{"client": "console", "roles": ["view"]}]})
        self.assertEqual(
            realm["users"],
            [{"username": "demo", "clientRoles": {"commerce-api": ["yankee:read"]}}, {"username": "buyer"}])
        self.assertIn('\r\n  "clients": [\r\n', self.edits[realm_files.REALM])

    def test_a_role_another_file_names_or_another_client_is_capped_at_stays(self):
        self.write("src/BFF/P.cs", 'Policy("zulu:write");\n')
        self.realm["clientScopeMappings"]["commerce-api"].append({"client": "xray-api", "roles": ["zulu:read"]})

        self.assertEqual(self.vocabulary(self.left()), ["zulu:read", "zulu:write", "yankee:read"])
        # What an earlier step of the same removal made of the file is what is read.
        self.assertEqual(self.vocabulary(self.left({"src/BFF/P.cs": "Policy();\n"})), ["zulu:read", "yankee:read"])

    def test_a_role_only_a_file_that_goes_too_names_goes_with_it(self):
        part = "src/BFF/Zulu.cs"
        self.write(part, 'Policy("zulu:write");\n')
        self.left()

        edits = realm_files.without_realm(self.root, Names("Zulu"), [*GONE, part], {})

        self.assertIn("zulu:write", self.vocabulary(json.loads(self.edits[realm_files.REALM])))
        self.assertEqual(self.vocabulary(json.loads(edits[realm_files.REALM])), ["yankee:read"])

    def test_a_role_its_owner_left_for_the_client_goes_with_the_client(self):
        """The importer's grant outlives the service that asks for it, until the importer goes as well."""
        (self.root / "src/Services/Yankee/P.cs").unlink()

        self.assertEqual(self.vocabulary(self.left()), [])

    def test_the_lists_that_repeat_the_realm_lose_the_same_lines(self):
        suite = (
            '            [\n                "yankee:read",\n                "zulu:read"\n            ]);\n'
            '        new("web-bff", "s"),\n        new("zulu-worker", "s", Audience, "yankee:read")\n    ];\n'
            '    [InlineData(Bff, "")]\n    [InlineData("zulu-worker", "s")]\n')
        self.write(realm_files.SUITES[0], suite)
        self.write(
            realm_files.LOGINS,
            "| User | Password | Holds |\n|---|---|---|\n| `demo` | `demo` | `zulu:read`, `yankee:read` |\n"
            "| `buyer` | `buyer` | `zulu:write` |\n| `zulu` | `zulu` | `zulu:write` and nothing else |\n`zulu:read` | x\n")
        self.left()

        self.assertEqual(
            self.edits[realm_files.SUITES[0]],
            '            [\n                "yankee:read"\n            ]);\n        new("web-bff", "s")\n    ];\n'
            '    [InlineData(Bff, "")]\n')
        self.assertEqual(
            self.edits[realm_files.LOGINS],
            "| User | Password | Holds |\n|---|---|---|\n| `demo` | `demo` | `yankee:read` |\n"
            "| `buyer` | `buyer` | nothing |\n`zulu:read` | x\n")

    def test_a_service_the_realm_does_not_know_edits_nothing(self):
        self.left()
        self.assertEqual(realm_files.without_realm(self.root, Names("Xray"), ["src/Services/Xray"], {}), {})
        (self.root / realm_files.REALM).unlink()
        self.assertEqual(realm_files.without_realm(self.root, Names("Zulu"), GONE, {}), {})


if __name__ == "__main__":
    unittest.main()
