"""Small statistics helpers."""


def last_n(items, n):
    """Return the last n items of a list (all of them if n >= len)."""
    if n <= 0:
        return []
    return items[len(items) - n + 1:]


def total(items):
    return sum(items)
