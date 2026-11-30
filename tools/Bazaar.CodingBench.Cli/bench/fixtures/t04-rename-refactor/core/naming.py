"""Name formatting."""


def fmt_name(first, last):
    return f"{last.upper()}, {first.title()}"


def fmt_name_list(pairs):
    return [fmt_name(f, l) for f, l in pairs]
