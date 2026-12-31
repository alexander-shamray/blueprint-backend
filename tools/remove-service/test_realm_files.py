"""What a removed service takes out of the realm and out of the object store, in a made-up tree (ADR-447).

Run: cd tools/remove-service && py -3.14 -m unittest
"""

import json
import tempfile
import unittest
from pathlib import Path

import remove_service  # noqa: F401  first: it puts tools/new-service on sys.path
import realm_files
import store_files
from new_service import Names, ScaffoldError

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


class StoreFilesTests(Tree):
    IDENTITY = (
        '    {{\n      "name": "{0}",\n      "credentials": [{{ "accessKey": "{0}-svc" }}],\n'
        '      "policyNames": [{1}]\n    }}')

    def identities(self, *blocks: str) -> str:
        return '{\n  "identities": [\n' + ",\n".join(blocks) + "\n  ]\n}\n"

    def left(self) -> tuple[dict[str, str], list[str]]:
        return store_files.without_store_account(self.root, Names("Zulu"))

    def test_the_account_goes_with_its_own_policy_its_line_its_pair_and_its_secrets(self):
        yankee, zulu = self.IDENTITY.format("yankee", '"shared"'), self.IDENTITY.format("zulu", '"shared", "own"')
        put = "s3.policy -put -name {0} -file /p/{0}.json\r\n"
        pair = '    "{0}": ("OBJECT_STORE_{1}_ACCESS_KEY", "OBJECT_STORE_{1}_SECRET_KEY"),\n'
        handed = "          OBJECT_STORE_{0}_ACCESS_KEY: x\n          OBJECT_STORE_{0}_SECRET_KEY: x\n"
        self.write(store_files.SCRIPT, put.format("shared") + put.format("own"))
        self.write(store_files.CHECK, pair.format("yankee", "YANKEE") + pair.format("zulu", "ZULU"))
        self.write(store_files.WORKFLOW, handed.format("YANKEE") + handed.format("ZULU"))
        needs = "| Secrets | {0}`OBJECT_STORE_HEARTBEAT_URL` |\n"
        listed = "`OBJECT_STORE_ZULU_ACCESS_KEY`, `OBJECT_STORE_ZULU_SECRET_KEY`, "
        self.write(store_files.NEEDS, needs.format(listed))
        for policy in ("shared", "own"):
            self.write(f"{store_files.STORE}/policies/{policy}.json", "{}")

        for order in ((yankee, zulu), (zulu, yankee)):
            with self.subTest(last=order[1] is zulu):
                self.write(store_files.IDENTITIES, self.identities(*order))
                edits, gone = self.left()

                self.assertEqual(
                    edits,
                    {
                        store_files.IDENTITIES: self.identities(yankee),
                        store_files.SCRIPT: put.format("shared"),
                        store_files.CHECK: pair.format("yankee", "YANKEE"),
                        store_files.WORKFLOW: handed.format("YANKEE"),
                        store_files.NEEDS: needs.format("")})
                self.assertEqual(gone, [f"{store_files.STORE}/policies/own.json"])

    def test_an_account_written_another_way_is_refused_and_no_account_is_nothing_to_do(self):
        self.write(store_files.IDENTITIES, '{"identities": [{"name": "zulu"}]}')
        with self.assertRaisesRegex(ScaffoldError, "lines of its own"):
            self.left()
        self.write(store_files.IDENTITIES, self.identities(self.IDENTITY.format("yankee", "")))
        self.assertEqual(self.left(), ({}, []))
        (self.root / store_files.IDENTITIES).unlink()
        self.assertEqual(self.left(), ({}, []))


if __name__ == "__main__":
    unittest.main()
