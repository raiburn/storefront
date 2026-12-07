# Web: accounts

## Built
- **React Router** (`react-router` v7) replaces the `?product=` switch: `/`, `/products/:slug`, `/signin`, `/register`, `/admin/users`. `AppLink` is passed to Stylhero's `LinkProvider`, so every Stylhero `Link`, `AppBar` link and `Button href` navigates without a page reload.
- `auth/session.ts`: access token in memory only; `refreshSession()` shares one in-flight request; `apiFetch()` adds the Bearer token and on a 401 refreshes once and retries.
- `auth/AuthProvider.tsx`: restores the session from the refresh cookie on load; `login`, `register`, `logout`.
- `auth/AuthPages.tsx`: Sign in and Create account with show/hide password; sign-in returns you to the page that sent you there.
- `admin/UsersPage.tsx`: search, roles as badges, "Locked" badge, Admin switch (disabled on your own row), pagination. `RequireAdmin` guards it: signed out → sign in; customer → home.
- Account `Menu` in the `AppBar`: name, "Admin: users" for admins, "Sign out".

## Tests
21 Vitest tests (8 catalog, now rendered through the router, and 13 auth/admin). `test/render.tsx` renders the whole app at a URL with a fake API.

## Checked in Chrome against the real API
Create account → signed in → reload keeps the session (StrictMode's double refresh shares one request) → `/admin/users` as a customer goes home → Sign out → reload stays signed out. The admin screen wasn't clicked through in the browser (covered by tests); Oscar can sign in as `admin@storefront.local` with the password in `dotnet user-secrets list`.

## Stylhero components used
AppBar (+ `actions`), Menu, Button (`href`, `loading`), Card, Input (`end` slot), IconButton, Alert, Link, Text, Stack, Table, Badge, Switch, Pagination, Skeleton, EmptyState, Spinner, LinkProvider, `sh-visually-hidden`.

## Stylhero gaps found
- `Card` `titleAs` doesn't allow `"h1"`; a page that is one card (sign in) needs its heading to be the page `h1`. Worked around with a `Text variant="h1"` above the card.
- `Grid` has no `as` prop (from the catalog feature).
- No exported `VisuallyHidden` component; used the `sh-visually-hidden` class directly.
