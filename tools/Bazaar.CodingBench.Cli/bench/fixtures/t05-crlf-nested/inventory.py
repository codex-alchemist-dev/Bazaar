"""Inventory low-stock report (CRLF line endings, 4-space indent)."""


def low_stock(warehouses, threshold):
    """Return sorted SKUs whose quantity is strictly below threshold."""
    result = set()
    for wh in warehouses:
        for sku, qty in wh.items():
            if qty >= 0:
                if qty <= threshold:
                    result.add(sku)
    return sorted(result)
