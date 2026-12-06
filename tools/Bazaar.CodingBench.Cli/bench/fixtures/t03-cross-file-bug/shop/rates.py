"""Discount rates per customer tier (percent off)."""

TIERS = {"basic": 0, "silver": 5, "gold": 10}


def discount_rate(tier):
    """Return the discount as a fraction, e.g. 0.05 for 5 percent."""
    return TIERS[tier] / 10
