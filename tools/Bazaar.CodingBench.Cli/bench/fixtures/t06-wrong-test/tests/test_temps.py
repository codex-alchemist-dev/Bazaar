import unittest

from temps import c_to_f


class TempTests(unittest.TestCase):
    def test_freezing(self):
        self.assertEqual(c_to_f(0), 32)

    def test_boiling(self):
        self.assertEqual(c_to_f(100), 200)


if __name__ == "__main__":
    unittest.main()
