# Architecture

```mermaid
flowchart LR
    WPF[WPF views] --> VM[CommunityToolkit view models]
    VM --> S[Workflow services]
    S --> A[Application contracts and role policy]
    S --> D[Domain objects and monetary rules]
    S --> EF[EF Core context factory]
    EF --> SQL[(SQL Server)]
    S --> F[QuestPDF, ClosedXML, ZXing.Net]
    A --> D
```

The solution uses Clean Architecture project references and MVVM. The infrastructure workflow classes implement application use cases and expose their APIs to the desktop composition root. State changes belong to services. The window handles keyboard focus, password controls and grid columns. Generic Host registers a context factory and services, while Serilog writes local, rolling diagnostics.

A desktop process holds one session. A service creates a fresh context for each operation. SQL queries back the dashboard and page records. Most mutations acquire a transaction-owned database lock before reading business state. Completed postings are append-only. The runtime database role grants each table the operations its workflows require.

## Purchasing and sales

```mermaid
flowchart LR
    PD[Purchase draft] --> PO[Order sent]
    PO --> PR[Partial receipt]
    PR --> PR
    PR --> PF[Receipt complete]
    PO --> PF
    PR --> PI[Stock increase and payable]
    PF --> PI
```

```mermaid
flowchart LR
    A[Add products to POS] --> D[Persist draft]
    D --> H[Hold and resume]
    H --> P[Complete sale]
    D --> P
    P --> C[Check stock and snapshot cost]
    C --> X[Commit stock, sale, ledger and any initial payments]
```

## Return workflow

```mermaid
flowchart LR
    O[Original sale or purchase receipt] --> Q[Check prior returns and eligible quantity]
    Q --> M[Allocate original net and tax]
    M --> R[Move stock when eligible]
    R --> A[Commit return, audit and signed account entry]
    A --> P[Record any actual refund separately]
```

The purchase and sales workflows share normalized order and posting tables, distinguished by kind. Return eligibility is tracked per original posting line so a receipt cannot be returned twice against different shipments.
