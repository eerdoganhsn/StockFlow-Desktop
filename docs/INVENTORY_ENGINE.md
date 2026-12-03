# Inventory engine

The system values stock at weighted-average cost per product and warehouse. For an inbound movement, average cost becomes `(on-hand × prior average + quantity × inbound cost) / new on-hand`, rounded to six decimal places. Purchasing uses order net value after discounts divided by ordered quantity, excluding tax. Outbound movements use current warehouse average. Sale lines retain the posted cost. A sellable sales return enters at that original cost. Damaged sales returns are recorded on the return posting and leave saleable stock unchanged.

On-hand and reserved quantities are checked in both the domain and database. Stock summaries multiply warehouse on-hand by warehouse average cost. Inventory in transit is tracked by transfer lines, outside warehouse on-hand totals. On-hand units across products are a workload indicator because units may differ.

```mermaid
flowchart LR
    D[Draft] --> A[Approve and reserve source]
    A --> T[Dispatch and record transit cost]
    T --> C[Receive into destination]
    D --> X[Cancel]
    A --> X2[Cancel and release reservation]
```

```mermaid
flowchart LR
    S[Snapshot quantities and row versions] --> C[Enter physical counts]
    C --> A[Review discrepancies]
    A --> R[Recheck inventory row versions]
    R -->|Current| P[Post corrective movements]
    R -->|Changed| N[Cancel and recount]
```

Opening-stock import requires a new product–warehouse inventory pair. Later corrections use signed adjustment movements and require a reason.
