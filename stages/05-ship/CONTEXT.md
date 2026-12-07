# 05 · Ship

Open the PR, make sure it's deployable, and finish the lesson.

## Inputs
- Every `output/<feature>.md` from stages 01–04.
- `references/aws.md`.

## Process
1. Lambda check: nothing new depends on local disk, long-running background work, or in-memory state between requests. New settings come from configuration (environment variables on Lambda), and new secrets are added to the Secrets Manager plan in `references/aws.md`.
2. Update `README.md`: "What works today", the API table, the roadmap checkboxes.
3. Finish `learn/NN-<feature>.md` from the lesson notes in the stage outputs: concepts, where they are in the code, TypeScript comparison, one exercise. Link it from `learn/README.md`.
4. Branch, commit, push, open the PR. The PR description links the spec and the lesson.
5. Watch CI; fix failures.
6. If the CV bullets for Storefront describe this feature, note whether they're now true.

## Outputs
- The PR.
- `output/<feature>.md`: PR link, CI result, what's left.

## Check (gate)
- CI passes.
- Oscar has read the lesson. Merge when CI passes (standing approval).
