# 04 · Web

Build the React screens with Stylhero.

## Inputs
- `../01-spec/output/<feature>.md`: screens sketch.
- `../03-api/output/<feature>.md`: endpoints as built.
- `_config/conventions.md` (Web section).
- Stylhero docs: https://raiburn.github.io/stylhero/components/ (`@stylhero/ui`).

## Process
1. Add the API types and calls to `web/src/<feature>/api.ts`, matching the C# DTOs field by field.
2. Build screens from Stylhero components only; no hand-rolled buttons, inputs or cards. If Stylhero lacks something, note it in the output as a Stylhero candidate instead of building a one-off.
3. Handle loading, empty and error states on every screen.
4. Write Vitest + Testing Library tests: render with a mocked `fetch`, query by role and label like a screen reader would.
5. Run API + `npm run dev` and look at it in a browser at desktop and phone width.

## Outputs
- Code and tests in `web/src/<feature>/`.
- `output/<feature>.md`: screens built, Stylhero components used, Stylhero gaps found.

## Check
- `npm run typecheck`, `npm test`, `npm run lint` and `npm run build` pass in `web/`.
- Seen working in a browser.
