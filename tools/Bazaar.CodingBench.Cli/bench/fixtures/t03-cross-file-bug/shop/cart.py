"""Cart totals."""
from shop.pricing import final_price


def cart_total(prices, tier):
    return final_price(sum(prices), tier)
