import unittest

from counter import count_words


class CounterTests(unittest.TestCase):
    def test_simple(self):
        self.assertEqual(count_words("a b c"), 3)

    def test_multiple_spaces(self):
        self.assertEqual(count_words("a   b"), 2)

    def test_empty(self):
        self.assertEqual(count_words(""), 0)


if __name__ == "__main__":
    unittest.main()
