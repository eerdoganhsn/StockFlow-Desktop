# SQL concurrency and retry behavior

Each write opens its own EF Core context and SQL Server transaction. The transaction acquires a SQL Server application lock named `StockFlow.Write`, scoped to the database. This serializes business writes across client processes and gives product, inventory, order, and account checks a consistent transaction boundary. SQL Server releases the lock at completion. A database-wide write lock limits throughput during write-heavy workloads.

Inventory has a SQL Server `rowversion` column and a check constraint. The application retries row version conflicts, SQL deadlocks and application-lock timeouts a maximum of twice after the initial attempt. Failed work rolls back together. The lock and FK constraints protect decisions made across multiple rows when all writers use the workflow boundary.

Posting methods require a nonempty operation key. An audit-linked request stores the actor, action, SHA-256 input fingerprint, and original result. The same actor can safely retry the same operation with the same key. Reusing a key for different inputs produces an error. The desktop retains recent pending keys in memory during workflow retries. After an application restart, inspect history before repeating a request with an unknown outcome.

Stocktaking rejects a stale snapshot, including reservations and newly created inventory rows, and requires a recount. Transfer approval reserves source stock and releases it when dispatch or cancellation posts.
