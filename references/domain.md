# Domain glossary

| Word | In code | Meaning |
| --- | --- | --- |
| Category | `Category` | A group of products for browsing (Outerwear, Shirts). |
| Product | `Product` | What the customer sees on a product page. Not sold directly. |
| Variant | `ProductVariant` | The thing actually sold: one size/color of a product, with its own SKU and price. |
| SKU | `Sku` | Stock keeping unit, the variant's unique code (e.g. `JKT-CNV-M-BRN`). |
| Almacén | `Warehouse` | A place that holds stock: a warehouse, a store's back room. Identified by a short code (`MAIN`, `HMO-01`). |
| Existencia | `InventoryLevel` | How many units of one variant one almacén has. *On hand* = physically there; *reserved* = promised to orders not yet shipped; *available* = on hand − reserved. |
| Movimiento | `StockMovement` | One change to on-hand stock, kept forever as a ledger: entrada (receipt), salida (issue), ajuste (adjustment), traspaso (transfer between almacenes), venta (sale). |
| Punto de reorden | `ReorderPoint` | When available stock drops to this, the item shows as low stock. |
