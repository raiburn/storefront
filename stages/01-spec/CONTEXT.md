# 01 · Spec

Turn a feature request into a spec that's small enough to build and test.

## Inputs
- The request, from Oscar in chat.
- `references/domain.md`: the words we use (product, variant, almacén, movement…).
- Earlier specs in `output/`, so new ones don't contradict them.
- The current code, only to know what already exists.

## Process
1. Restate the goal in one or two sentences: who uses it, and what they can do afterwards that they can't now.
2. List the rules as testable sentences ("A transfer can't move more than the source almacén has available").
3. Sketch the data: new entities, changed entities, and how existing rows are migrated.
4. Sketch the API: method, path, request, response, error cases (status codes).
5. Sketch the screens, if any, naming the Stylhero components to use.
6. Name what's out of scope.
7. List **open questions** with a recommended answer for each.
8. List the C#/.NET concepts the feature will teach (they become the lesson in 05).

## Outputs
- `output/<feature>.md` with the sections above.

## Check (gate)
- Every rule can become a test.
- Oscar has answered the open questions in chat. **Stop here until he has.** Record the answers in the spec under "Decisions".
