"""Greetings."""
from core.naming import fmt_name


def greet(first, last):
    return "Dear " + fmt_name(first, last)
