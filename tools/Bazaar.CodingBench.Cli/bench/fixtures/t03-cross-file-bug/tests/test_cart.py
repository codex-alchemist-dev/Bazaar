import unittest

from shop.cart import cart_total


class CartTests(unittest.TestCase):
    def test_basic_no_discount(self):
        self.assertEqual(cart_total([10.0, 20.0], "basic"), 30.0)

    def test_silver_five_percent(self):
        self.assertEqual(cart_total([100.0], "silver"), 95.0)

    def test_gold_ten_percent(self):
        self.assertEqual(cart_total([50.0, 50.0], "gold"), 90.0)


if __name__ == "__main__":
    unittest.main()
