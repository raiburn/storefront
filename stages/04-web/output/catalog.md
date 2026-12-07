# Web: catalog

## Built
- `web/src/catalog/CatalogPage.tsx`: search (debounced 300 ms), category, sort, in-stock filter, product grid, pagination; loading skeletons, empty state, error alert.
- `web/src/catalog/ProductPage.tsx`: variant picker (first in-stock variant preselected, sold-out ones disabled), price of the selected variant. "Add to cart" is disabled until the cart feature.
- `web/src/catalog/api.ts`: typed client matching `Catalog/CatalogDtos.cs`.
- 8 Vitest tests. Checked in Chrome against the real API.

## Stylhero components used
AppBar, SkipLink, Container, Stack, Grid, Text, Input, Select, Checkbox, Card, Link (`tone="ink" stretched`, so the whole card is clickable), Badge, Skeleton, EmptyState, Alert, Pagination, Spinner, Button, RadioGroup.

## Stylhero gaps found
- `Grid` has no `as` prop, so a product grid can't be a real `<ul>`; used `role="list"`/`role="listitem"` instead. Candidate: add `as` to `Grid` like `Stack` and `Container` have.
