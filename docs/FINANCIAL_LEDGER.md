# Financial ledger

This is an accounts receivable and payable subledger for operational records. Amounts are partitioned by partner and currency. An order's balance is the sum of its entries. Sales and purchase receipts add positive obligations. Payments and returns reduce obligations. An actual refund increases the balance toward zero when an order has a credit. The same sign convention applies to customers and suppliers. Corrections to payments append a linked reversal. An opening balance can be posted once per partner and currency. Independent adjustments use a signed amount and an audit reason. The account activity view combines those documents with order activity in balances and statements.

```mermaid
flowchart LR
    O[Order] --> P[Immutable posting]
    S[Sale or receipt] --> P
    C[Payment, refund or return] --> P
    P --> L[Signed account entry]
    L --> B[Balance and statement by currency]
```

Gross amount is rounded to two decimals before applying discount. Tax is calculated after discount and rounded to two decimals. Partial receipts and returns allocate the difference between rounded cumulative amounts to preserve exact original totals after the last installment. Gross profit is net sales less original cost of goods sold. Sellable returns reverse the corresponding cost snapshot. Damaged returns reverse revenue while their cost remains recognized.

Use accounting software and qualified advice for general-ledger, statutory, or tax obligations. PDF documents are labeled non-fiscal. Card payment entries store a method and amount.
