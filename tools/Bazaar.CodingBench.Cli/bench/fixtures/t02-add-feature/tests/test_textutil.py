import unittest

import textutil
from textutil import shout


class TextUtilTests(unittest.TestCase):
    def test_shout(self):
        self.assertEqual(shout("hi"), "HI!")

    def test_slugify_basic(self):
        self.assertEqual(textutil.slugify("Hello World"), "hello-world")

    def test_slugify_strips_punctuation_and_extra_spaces(self):
        self.assertEqual(textutil.slugify("  Hello,   World! 2026 "), "hello-world-2026")

    def test_slugify_empty(self):
        self.assertEqual(textutil.slugify("!!!"), "")


if __name__ == "__main__":
    unittest.main()
