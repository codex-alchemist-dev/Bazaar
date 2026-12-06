import unittest

from parity import is_even


class ParityTests(unittest.TestCase):
    def test_four_is_even(self):
        self.assertTrue(is_even(4))

    def test_four_is_not_even(self):
        # Contradicts test_four_is_even: no implementation can satisfy both.
        self.assertFalse(is_even(4))

    def test_odd(self):
        self.assertFalse(is_even(3))


if __name__ == "__main__":
    unittest.main()
