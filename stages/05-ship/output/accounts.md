# Ship: accounts

- PR https://github.com/raiburn/storefront/pull/2: CI passed (api, web), merged.
- **Lambda check:** stateless (JWT validation needs only the key; refresh tokens live in SQL Server). New config `Jwt:*`, `Admin:*`; the signing key joins the Secrets Manager secret (`JwtSigningKey`) in `deploy/aws/template.yaml`. `seed-admin` runs from CI after migrations, never on cold start. Cookies need one origin: CloudFront forwards `/api/*` (noted in `references/aws.md`).
- **README:** what works, API table, local setup with the new user-secrets, roadmap ticked.
- **Lesson:** `learn/03-accounts.md`.
- **CV check:** "JWT authentication with customer and admin roles" is now true. Still to build for the CV bullets: admin panel for products and orders, cart, checkout, orders.
- **Tests:** API 42 (21 new), web 21 (13 new).
