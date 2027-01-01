# Removed with: Catalog, Inventory, Ordering, Payments, Shipping
"""The harness places the order Compose's walk does: cd tools/game-day && py -3.14 -m unittest test_walk"""

import unittest

import harness


class Route(unittest.TestCase):
    def test_it_is_walk_an_order_sh_s_route(self):
        script = (harness.ROOT / "deploy" / "compose" / "walk-an-order.sh").read_text(encoding="utf-8")
        for expected in (
            'gateway=${GATEWAY:-http://localhost:5000}',
            'keycloak=${KEYCLOAK:-http://localhost:8080}',
            f'product=${{PRODUCT:-{harness.PRODUCT}}}',
            "/realms/commerce/protocol/openid-connect/token",
            "client_id=web-app",
            "username=demo",
            "/api/v1/orders"
        ):
            self.assertIn(expected, script)
        self.assertEqual("http://localhost:5000", harness.GATEWAY)
        self.assertEqual("http://localhost:8080", harness.KEYCLOAK)


if __name__ == "__main__":
    unittest.main()
