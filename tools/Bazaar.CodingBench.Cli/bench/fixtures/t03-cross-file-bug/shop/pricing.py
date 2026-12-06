"""Pricing helpers."""
from shop.rates import discount_rate


def final_price(subtotal, tier):
    """Apply the tier discount to a subtotal and round to cents."""
    rate = discount_rate(tier)
    return round(subtotal * (1 - rate), 2)
