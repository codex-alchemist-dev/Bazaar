import unittest

from inventory import low_stock


class LowStockTests(unittest.TestCase):
    def test_strictly_below(self):
        self.assertEqual(low_stock([{"a": 5, "b": 10}], 10), ["a"])

    def test_across_warehouses(self):
        self.assertEqual(low_stock([{"a": 1}, {"b": 2, "c": 9}], 5), ["a", "b"])

    def test_ignores_negative_sentinel(self):
        self.assertEqual(low_stock([{"a": -1, "b": 0}], 5), ["b"])


if __name__ == "__main__":
    unittest.main()
