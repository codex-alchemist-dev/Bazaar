import unittest

from core.greeting import greet
from core.naming import format_name, format_name_list
from core.report import header


class NamingTests(unittest.TestCase):
    def test_format_name(self):
        self.assertEqual(format_name("ada", "lovelace"), "LOVELACE, Ada")

    def test_format_name_list(self):
        self.assertEqual(format_name_list([("alan", "turing")]), ["TURING, Alan"])

    def test_header(self):
        self.assertEqual(header("grace", "hopper"), "Report for HOPPER, Grace")

    def test_greet(self):
        self.assertEqual(greet("linus", "torvalds"), "Dear TORVALDS, Linus")


if __name__ == "__main__":
    unittest.main()
