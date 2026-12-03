# StockFlow Desktop test report

This report records the 2026-12-02 acceptance run. See [development status](DEVELOPMENT_STATUS.md) for the 1.0.0 Release checks.

Test date: 2026-12-02. Release builds ran on Windows with .NET SDK 10.0.404 and disposable SQL Server 2022 containers. SQL and WPF tests were explicitly enabled. The Release build produced zero warnings and errors, and whitespace validation passed.

## Final result

**21 passed, 0 failed, 0 skipped.** The SQL integration project passed 7 tests. The unit/WPF project passed 14 tests. Every result below comes from the final VSTest TRX files and captured test output. The WPF harness opened a real native window and invoked actual controls via WPF AutomationPeer. Dialog responses were scripted and the workflow used an actual restricted SQL connection. Published startup and restart ran in separate Windows processes.

SQL suite wall time was 38.844 s. Windows unit/WPF suite wall time was 56.972 s.

## Requested scenarios

When rows share a test, their duration is the measured duration of that covering test. The race and startup/restart rows also have independently measured stages. B1 sums the four individual barcode-case durations.

| # | Scenario | Expected result | Actual result | Status | Duration |
| --- | --- | --- | --- | --- | --- |
| 1 | Application startup and connection | Published Windows x64 process opens; restricted runtime credentials can connect and sign in. | Published process reached its main window and was closed by the test harness. The WPF harness used the same restricted SQL login to sign in and load the dashboard. | Passed | 1998 ms (W1 stage) |
| 2 | Clean database and migrations | Fresh database gets all migrations; rerun has no pending work. | Database was initially absent. All 4 migrations applied, and a second migration call left none pending. Upgrade coverage also ran in S6. | Passed | 7.121 s (S1) |
| 3 | Demo initialization | Seed persists the documented demonstration counts and transaction history; duplicate seed is rejected. | 5 warehouses, 10 categories, 10 brands, 100 products, 30 customers, 15 suppliers, and 5 demo accounts. Receipts, sales, ledger, zero-stock inventory, and notices exist. Repeat seed rejected. | Passed | 7.121 s (S1) |
| 4 | Login with every role | All eight persisted roles can sign in and use their permitted operations. | SuperAdmin, Admin, WarehouseManager, SalesManager, SalesClerk, PurchasingManager, Accountant, and Viewer authenticated. Each account ran representative permission checks. | Passed | 7.121 s (S1) |
| 5 | Unauthorized access | Service calls reject prohibited reads/writes and logged-out sessions. | Representative disallowed actions and post-logout catalog reads were rejected. WPF Viewer navigation excluded the finance and sales-report capabilities under test. | Passed | 7.121 s (S1) |
| 6 | Product creation and editing | New product and changed name/price persist. | Catalog service returned the edited product under its new name and the selling price of 24. Product creation also ran via the WPF button. | Passed | 2.556 s (S2) |
| 7 | Unique SKU and barcode | Duplicates fail independently. | Both duplicate SKU and duplicate barcode writes were rejected by the SQL-backed service. | Passed | 2.556 s (S2) |
| 8 | Create purchase order | Draft persists with line quantities, and creation alone does not create stock. | 5-unit draft and line persisted. On-hand remained zero until receipt. WPF also created an order through its toolbar. | Passed | 2.556 s (S2) |
| 9 | Partial and complete receipts | Receive part, reject excess, then complete the remainder exactly once. | 2 units posted and left the order PartiallyReceived. An excessive receipt failed. Receiving the remaining 3 marked the order Completed. | Passed | 2.556 s (S2) |
| 10 | Weighted-average inventory cost | 5 units at 10 plus 3 at 20 yield average 13.75 and inventory value 110. | SQL returned 8 units at average 13.75 and value 110. After one unit was returned to the supplier, the remaining 7 retained the average cost of 13.75. | Passed | 2.556 s (S2) |
| 11 | Warehouse transfers | Approval reserves stock, dispatch and receipt balance both warehouses; contention rejects excess. | One of two 6-unit reservations succeeded against 10 units. Dispatch and receipt posted. The WPF scenario also transferred 30 of 100 units. | Passed | 2.346 s (S5) |
| 12 | Stocktaking and discrepancies | Stale counts fail; approved count adjusts warehouse stock. | A stale snapshot was rejected. A later adjustment brought the counted warehouse to 2 units. A separate zero-expected line created 3 units at unit cost 7. WPF exercised start, submit, and approval. | Passed | 31.228 s (S6) |
| 13 | POS sale completion | Barcode, quantities, checkout and receipt lead to a persisted sale. | WPF POS posted a 5-unit sale for TRY 120 with a TRY 50 cash record and generated a receipt. The persisted sale was found after restart. | Passed | 56.004 s (W1) |
| 14 | Insufficient stock | Sales above available stock are rejected. | 15 distinct completion requests were rejected with the insufficient available stock error; none advanced its draft. | Passed | 4.519 s (S3) |
| 15 | Twenty simultaneous sales | At most five 2-unit completions against 10 units; no negative stock or partial posting. | 5 committed and 15 rejected. Movement snapshots were 10 -> 8 -> 6 -> 4 -> 2 -> 0. Five postings matched five movements and five ledger entries totaling TRY 240. | Passed | 641 ms race; S3 4.519 s |
| 16 | Duplicate sale submission | Repeated submission of the same request posts once. | Four simultaneous same-key retries returned the same sale posting. An extra submission with a different key against the completed order was rejected. | Passed | 7.586 s (S4) |
| 17 | Failure rollback | A failure after writes but before commit rolls back every side effect. | The interceptor observed 12 saved EF state entries within the open transaction before throwing. Inventory stayed at 10; order and lines stayed draft/unposted; postings, ledger, sale movement, audit and operation key were absent after failure. | Passed | 7.586 s (S4) |
| 18 | Partial customer payments | A partial payment lowers the outstanding amount; overlapping overpayment is rejected. | One TRY 60 payment posted against TRY 96. The competing payment was rejected and the balance became TRY 36. | Passed | 2.346 s (S5) |
| 19 | Sales returns | Original sale eligibility and request key prevent overreturn and duplicate effects. | Two concurrent same-key returns produced one 1-unit return; an over-return failed. A separate WPF return added 2 units and the restarted database held TRY 22 on that order. | Passed | 2.346 s (S5) |
| 20 | Purchase returns | Eligible return reduces inventory and posts credit at the original purchase amount. | One unit from the original receipt lowered stock from 8 to 7 and lowered tax-inclusive supplier payable from TRY 132 to TRY 120. | Passed | 2.556 s (S2) |
| 21 | Customer and supplier balances | Balances reconcile against signed postings. | Customer balance was TRY 12 after sale, payment, and return. Supplier balance was TRY 120 after receipts and return in a separate database. | Passed | 2.346 s (S5) |
| 22 | Financial ledger consistency | Order, posting, movement, ledger and idempotency records reconcile. | Each successful parallel sale had matching order, posting line, movement and TRY 48 ledger entry; exactly five successful completion keys matched persisted operations. Reversal and standalone account postings also passed in S6. | Passed | 4.519 s (S3) |
| 23 | PDF generation | Sales and label PDF writers produce readable output signatures. | The WPF sale produced a receipt file with a PDF header. The barcode sheet also had a PDF header; a separate SQL-backed receipt export passed. | Passed | 56.004 s (W1) |
| 24 | Excel import and export | Template import accepts valid rows, rejects formulas, and writes a usable workbook. | ClosedXML opened the exported inventory workbook and found the expected SKU. Product worksheet formula rejection, valid import, and WPF report exports passed. | Passed | 31.228 s (S6) |
| 25 | Barcode and QR | Code 128, EAN-13 and Turkish-text QR round-trip; bad EAN checksum is rejected. | All three values decoded exactly. The invalid EAN-13 example was rejected. | Passed | 0.109 s (B1) |
| 26 | Audit log generation | Posting and interaction generate linked immutable audit data. | SQL filters found sale-completion action and workstation metadata; the WPF audit grid displayed the return entry. Rejected transactions produced no sale-completion audit. | Passed | 31.228 s (S6) |
| 27 | Backup and restore | Protected backup writes and verifies; restore goes to a new database. | Restricted runtime backup was denied and alerts were deduplicated. Separate encrypted operator backup and verification succeeded. A new restore database contained the expected account and migration history. | Passed | 20.846 s (S7) |
| 28 | English and Turkish localization | Language selector changes real WPF labels and culture. | WPF AutomationPeer invoked the language control; POS title and window language switched to Turkish and back to English. | Passed | 56.004 s (W1) |
| 29 | Light and dark themes | Theme selector changes the actual window resources. | AutomationPeer invoked the theme control. Light and dark background colors were observed, then light was restored. | Passed | 56.004 s (W1) |
| 30 | Restart and persistence | Separate published app process opens again and a fresh SQL session sees prior data. | Distinct app processes opened. Fresh authenticated read found AUDIT-001 stock 70/27, a PartiallyReturned order, and TRY 22 outstanding. | Passed | 1892 ms (W1 stage) |

## Concurrency and replay

| Check | Observed |
| --- | --- |
| 20 independent SQL sessions, two units per completion, 10 initial units | 641 ms parallel phase. 5 commits, 15 stock rejections, zero final stock, and no negative movement balance. The SQL inventory constraint was enabled and trusted. |
| Rejected sale side effects | 15 pre-created drafts stayed Draft with zero posted quantities or cost snapshots. Only the five successful keys produced completion audits/operations, sale postings, stock movements and ledger rows. |
| Transfers | One of two overlapping reservations succeeded. The winner dispatched and was received. Destination received exactly 6 units. |
| Duplicate receipts | Two sessions received the same partial request key and obtained the same posting ID. Stock increased by 2 units exactly once. |
| Duplicate returns | Both sessions returned the same posting ID for an equal key. One return movement and one return posting persisted. An over-return with a new key failed. |
| Concurrent payments | Two TRY 60 submissions competed against a TRY 96 open sale. One payment posted and TRY 36 remained. |
| Rollback and duplicate sales | Failure was injected after EF saved inside the transaction and before commit. Four simultaneous retries of the rolled-back key produced one sale and one payment. Final stock was 8 and outstanding balance was TRY 40. |

## Identified issues and applied fixes

| Finding | Initial observed result | Applied fix | Final result |
| --- | --- | --- | --- |
| Turkish characters were altered in QR generation | Code 128, EAN-13 and checksum tests passed, while the Turkish QR round-trip failed. The decoded string changed İstanbul to Istanbul and ışıltı to isilti. | Configured the QR encoder for UTF-8 and retained the same-case encode/decode regression. | All four barcode tests passed. |
| Windows test compared language tag capitalization | First full run passed 20/21 tests. WPF returned en-us, while the test expected en-US with a case-sensitive comparison. | Made the language-tag assertions case-insensitive. The test continues to require Turkish and English and inspect the live window and its applied colors. | WPF test passed on rerun. |

## Covering test durations

| ID | Test case | Measured duration |
| --- | --- | --- |
| S1 | Clean install, seed, all roles | 7.121 s |
| S2 | Product, receipts, and valuation | 2.556 s |
| S3 | Twenty parallel sales | 4.519 s |
| S4 | SQL fault and sale replay | 7.586 s |
| S5 | Transfer, payment, and return races | 2.346 s |
| S6 | Broader transactional, catalog, report, and file workflows | 31.228 s |
| S7 | SQL backup and recovery | 20.846 s |
| W1 | Published startup/restart and WPF acceptance | 56.004 s |
| B1 | Code 128 round-trip | 0.045 s |
| B1 | EAN-13 round-trip | 0.009 s |
| B1 | QR round-trip | 0.055 s |
| B1 | Invalid EAN-13 checksum | 0.000 s |

The acceptance run produced SQL and Windows/unit TRX files. Raw test logs and the test publish output remain local because they can contain host-specific paths. Use the published test commands to reproduce the checks.

Physical scanner, printer, monitor-DPI, and installer testing remain outside this run. The Windows test drove the barcode command and inspected generated files and real rendered control properties.
