# Data: background jobs

Spec: `../01-spec/output/background-jobs.md`. Next stage: `03-api`.

**No schema changes and no migration.** Both steps use indexes that already exist:
- the guest-cart cleanup uses `IX_Carts_UpdatedAt` (cart feature, made "for the future cleanup job");
- the refund step uses the filtered `IX_UnmatchedPayments_CreatedAt` (`WHERE ResolvedAt IS NULL`) from the webhooks feature.

Cart items are deleted by the database (`FK_CartItems_Carts_CartId … ON DELETE CASCADE`), which matters because `ExecuteDeleteAsync` doesn't run EF's own cascade.
