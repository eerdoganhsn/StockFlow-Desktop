# Database

SQL Server migrations live in `src/StockFlow.Infrastructure/Migrations`. Run migrations from a controlled administrator session before setting up the runtime principal. The migration defines foreign keys, unique keys, check constraints, decimal precision, and indexes. The application uses database-side transactions and EF projections.

```mermaid
erDiagram
    CATEGORY ||--o{ PRODUCT : classifies
    BRAND ||--o{ PRODUCT : groups
    UNIT ||--o{ PRODUCT : measures
    PRODUCT ||--o{ INVENTORY : held_as
    WAREHOUSE ||--o{ INVENTORY : stores
    PRODUCT ||--o{ STOCK_MOVEMENT : traces
    WAREHOUSE ||--o{ STOCK_MOVEMENT : records
    WAREHOUSE ||--o{ TRANSFER : participates
    TRANSFER ||--o{ TRANSFER_LINE : includes
    WAREHOUSE ||--o{ STOCK_COUNT : counted_by
    STOCK_COUNT ||--o{ COUNT_LINE : includes
    PARTNER ||--o{ TRADE_ORDER : places
    TRADE_ORDER ||--o{ TRADE_LINE : includes
    TRADE_ORDER ||--o{ POSTING : posts
    POSTING ||--o{ POSTING_LINE : includes
    POSTING ||--|| ACCOUNT_ENTRY : creates
    PARTNER ||--o{ ACCOUNT_DOCUMENT : receives
    USER ||--o{ AUDIT_EVENT : performs
```

- `Users` stores normalized login identifiers, a password hash, role, lockout, last successful login, and session stamp. `RoleGrants` maps the eight fixed role identifiers to assignable permissions.
- `Products` has unique code, SKU and optional barcode. `Partners` combines customer and supplier identities and keys codes within type.
- `Inventory` uses `(ProductId, WarehouseId)` as the primary key. Availability equals on-hand minus reserved quantity. SQL Server writes the concurrency token.
- `StockMovements`, `Postings`, `PostingLines`, `Ledger`, `Operations` and `AuditLog` keep transaction history. The runtime login has insert and read grants on these tables.
- `Counts` store snapshot versions and expected quantities. `Transfers` retain dispatched quantities and costs until receipt. `NotificationReads` records read state by user.

Money and quantities use SQL `decimal(28,6)`. Application validation sets a lower scale for posted amounts and physical quantities. Currency uses three uppercase codes and reports retain currency alongside amounts.
