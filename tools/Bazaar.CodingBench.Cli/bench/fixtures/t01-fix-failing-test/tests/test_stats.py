import unittest

from stats import last_n, total


class LastNTests(unittest.TestCase):
    def test_last_n_returns_n_items(self):
        self.assertEqual(last_n([1, 2, 3, 4, 5], 2), [4, 5])

    def test_last_n_larger_than_list(self):
        self.assertEqual(last_n([1, 2], 5), [1, 2])

    def test_last_n_zero(self):
        self.assertEqual(last_n([1, 2], 0), [])

    def test_total(self):
        self.assertEqual(total([1, 2, 3]), 6)


if __name__ == "__main__":
    unittest.main()
