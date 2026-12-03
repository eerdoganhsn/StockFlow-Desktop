# Demo

Use a fresh database named `StockFlowDemo`. Run the migration described in [installation](INSTALLATION.md) first. Set `STOCKFLOW_DEMO_PASSWORD` to a private demo-only password of at least 12 characters. Then run:

```powershell
dotnet run --project src/StockFlow.Desktop -- --seed-demo
```

This inserts 5 warehouses, 10 categories, 10 brands, 100 products, 30 customers and 15 suppliers. Seed purchases, receipts, sales, payments, stock movements and balances are posted through the real workflow services. SQL writes keep the data consistent. Demo seeding is intended for a fresh database and refuses an existing identity configuration.

| Login | Role |
| --- | --- |
| `admin@stockflow.local` | SuperAdmin |
| `warehouse@stockflow.local` | WarehouseManager |
| `sales@stockflow.local` | SalesClerk |
| `accountant@stockflow.local` | Accountant |
| `viewer@stockflow.local` | Viewer |

All accounts use the password you set for this demo. Switch to the restricted runtime SQL connection and open the client.

1. Sign in as `admin@stockflow.local` and check Dashboard.
2. In Products, create `P-DEMO-A` with SKU `SF-DEMO-A` and barcode `SFDEMO100`. Set purchase price 10, selling price 20 and tax 20. Select it and export a Code 128 PNG from **Barcode**.
3. Create a purchase order from **Example Supply 01** to **Central Distribution** for 100 units of that product. Choose **Send order**, then **Receive**, and enter 100. The quantity is 100.
4. Create a transfer from **Central Distribution** to **North Depot** for 30 units. Select the draft, choose **Approve**, **Dispatch**, then **Receive**. Warehouse quantities are 70 and 30.
5. Open Point of Sale. Select **North Depot** and **Sample Retail 01**. Press F2, enter `SFDEMO100` and press Enter. Double-click the cart line and change it to 5 units.
6. Complete the sale using a partial payment of TRY 50 and save the non-fiscal PDF. The merchandise total is TRY 120 including tax. North Depot has 25 units and the sale's balance is TRY 70.
7. Open Sales Returns, select the order and return 2 sellable units. North Depot has 27 units. The return credits TRY 48 and the balance becomes TRY 22.
8. From **Customer accounts** export the customer statement. Choose **Sales report** to export the postings and **Inventory report** to export an Excel workbook. Find the corresponding stock and ledger operations in **Audit log**.
