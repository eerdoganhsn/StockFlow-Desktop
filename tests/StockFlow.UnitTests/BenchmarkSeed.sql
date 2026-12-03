-- Executed only by the opt-in benchmark in its newly migrated disposable server.
SET XACT_ABORT ON;
SET NOCOUNT ON;
IF DB_NAME() NOT LIKE N'StockFlowBenchmark[_]%' OR EXISTS (SELECT 1 FROM dbo.Products)
    THROW 51002, 'The benchmark requires a fresh dedicated database.', 1;

BEGIN TRANSACTION;
DECLARE @actor uniqueidentifier = (SELECT Id FROM dbo.Users WHERE Username = 'ADMIN');
DECLARE @today datetime2 = CONVERT(date, SYSUTCDATETIME());
DECLARE @opening datetime2 = DATEADD(day, -61, @today);
DECLARE @unit uniqueidentifier = NEWID();
INSERT dbo.Units (Id, Name, Precision, FactorToBase, IsActive)
VALUES (@unit, N'Benchmark piece', 0, 1, 1);

SELECT value AS N, NEWID() AS Id, CONCAT(N'BENCH-W', RIGHT(CONCAT(N'00',value),2)) AS Code
INTO #Warehouses FROM GENERATE_SERIES(1, 20);
INSERT dbo.Warehouses (Id, Code, Name, Address, Description, IsActive)
SELECT Id, Code, CONCAT(N'Fictional Depot ', RIGHT(CONCAT(N'00',N),2)), '', '', 1 FROM #Warehouses;

SELECT value AS N, NEWID() AS Id, RIGHT(CONCAT(N'00000',value),5) AS Suffix
INTO #Partners FROM GENERATE_SERIES(1, 6000);
INSERT dbo.Partners (Id, Type, Code, Name, Contact, TaxNumber, Email, Phone, Address, Notes, CustomerType,
    FirstName, LastName, TaxOffice, City, Country, CreditLimit, CreditCurrency, PaymentTermsDays, CreatedAtUtc, IsActive)
SELECT Id, CASE WHEN N <= 5000 THEN 0 ELSE 1 END, CONCAT('BENCH-', Suffix),
    CONCAT(CASE WHEN N <= 5000 THEN N'Fictional Retail ' ELSE N'Fictional Supply ' END, Suffix),
    '', '', '', '', '', '', 0, '', '', '', '', '', 0, 'TRY', 30, @opening, 1 FROM #Partners;

SELECT value AS N, NEWID() AS Id, RIGHT(CONCAT(N'00000',value),5) AS Suffix,
    CONVERT(decimal(28,6), 10 + value % 40) AS Cost,
    CONVERT(decimal(28,6), 25 + value % 40) AS Price
INTO #Products FROM GENERATE_SERIES(1, 10000);
INSERT dbo.Products (Id, Code, Sku, Barcode, Name, Description, UnitId, PurchasePrice, SellingPrice, TaxRate,
    MinimumStock, MaximumStock, ReorderLevel, Currency, IsActive, CreatedAtUtc, UpdatedAtUtc)
SELECT Id, CONCAT('BENCH-P',Suffix), CONCAT('BENCH-S',Suffix), CONCAT('BENCH-B',Suffix),
    CONCAT(CHOOSE(N % 5 + 1, 'Cable', 'Bearing', 'Filter', 'Relay', 'Container'), ' ', Suffix),
    '', @unit, Cost, Price, 20, 5, 100, 10, 'TRY', 1, @opening, @opening FROM #Products;

-- Each product starts with 25 units in five different warehouses, followed by one credit sale in each.
SELECT p.Id AS ProductId, w.Id AS WarehouseId, c.Id AS PartnerId, p.Cost, p.Price,
    CAST(ROUND(p.Price * 0.20, 2) AS decimal(28,6)) AS Tax,
    DATEADD(minute, (p.N * 43 + shift.value * 101) % 86400, DATEADD(day, -59, @today)) AS SoldAt,
    NEWID() AS OrderId, NEWID() AS OrderLineId, NEWID() AS PostingId, NEWID() AS OpeningKey,
    NEWID() AS CreateKey, NEWID() AS CompleteKey
INTO #Sales
FROM #Products p CROSS JOIN GENERATE_SERIES(0, 4) shift
JOIN #Warehouses w ON w.N = (p.N - 1 + shift.value * 3) % 20 + 1
JOIN #Partners c ON c.N = ((p.N - 1) * 7 + shift.value) % 5000 + 1;

INSERT dbo.Inventory (ProductId, WarehouseId, QuantityOnHand, ReservedQuantity, AverageUnitCost, UpdatedAtUtc)
SELECT ProductId, WarehouseId, 24, 0, Cost, SoldAt FROM #Sales;

INSERT dbo.Orders (Id, Number, Kind, Status, PartnerId, WarehouseId, Currency, ActorId, CreatedAtUtc, PaymentDueUtc)
SELECT OrderId, CONCAT('SO-', CONVERT(char(8), SoldAt, 112), '-', REPLACE(LOWER(CONVERT(char(36), OrderId)), '-', '')),
    0, 3, PartnerId, WarehouseId, 'TRY', @actor, SoldAt, DATEADD(day, 30, SoldAt) FROM #Sales;
INSERT dbo.OrderLines (Id, OrderId, ProductId, ProductName, Sku, Quantity, UnitPrice, Discount, TaxRate,
    Net, Tax, Total, Posted, Returned, UnitCost)
SELECT s.OrderLineId, s.OrderId, s.ProductId, p.Name, p.Sku, 1, s.Price, 0, 20,
    s.Price, s.Tax, s.Price + s.Tax, 1, 0, s.Cost
FROM #Sales s JOIN dbo.Products p ON p.Id = s.ProductId;
INSERT dbo.Postings (Id, OrderId, Kind, ActorId, CreatedAtUtc, Note, Amount)
SELECT PostingId, OrderId, 0, @actor, SoldAt, '', Price + Tax FROM #Sales;
INSERT dbo.PostingLines (Id, PostingId, OrderId, OrderLineId, Quantity, UnitCost, Net, Tax, Sellable)
SELECT NEWID(), PostingId, OrderId, OrderLineId, 1, Cost, Price, Tax, 0 FROM #Sales;
INSERT dbo.Ledger (Id, PartnerId, PostingId, OrderId, Currency, Amount, CreatedAtUtc)
SELECT NEWID(), PartnerId, PostingId, OrderId, 'TRY', Price + Tax, SoldAt FROM #Sales;
INSERT dbo.StockMovements (Id, ProductId, WarehouseId, Type, Quantity, [Before], [After], UnitCost, ReferenceId,
    Description, ActorId, CreatedAtUtc)
SELECT NEWID(), ProductId, WarehouseId, 7, 25, 0, 25, Cost, OpeningKey, 'Benchmark initial adjustment', @actor, @opening
FROM #Sales
UNION ALL
SELECT NEWID(), ProductId, WarehouseId, 2, -1, 25, 24, Cost, PostingId, '', @actor, SoldAt FROM #Sales;

-- These keys belong to the fixture. Their fingerprints describe the same decimal inputs as the service JSON.
INSERT dbo.Operations (Id, ActorId, Action, Fingerprint, ResultId)
SELECT OpeningKey, @actor, 'Inventory.Adjust', CONVERT(char(64), HASHBYTES('SHA2_256', CONCAT(
    CAST('{"productId":"' AS varchar(max)), LOWER(CONVERT(char(36), ProductId)), '","warehouseId":"',
    LOWER(CONVERT(char(36), WarehouseId)), '","quantity":25,"cost":', CONVERT(int, Cost), ',"reason":"Benchmark initial adjustment"}')), 2), OpeningKey
FROM #Sales
UNION ALL
SELECT CreateKey, @actor, 'Order.Create', CONVERT(char(64), HASHBYTES('SHA2_256', CONCAT(
    CAST('{"Kind":0,"PartnerId":"' AS varchar(max)), LOWER(CONVERT(char(36), PartnerId)), '","WarehouseId":"',
    LOWER(CONVERT(char(36), WarehouseId)), '","Items":[{"ProductId":"', LOWER(CONVERT(char(36), ProductId)),
    '","Quantity":1,"UnitPrice":null,"Discount":0,"ExpectedUnitPrice":null,"ExpectedTaxRate":null,"ExpectedCurrency":null}]}')), 2), OrderId
FROM #Sales
UNION ALL
SELECT CompleteKey, @actor, 'Sale.Complete', CONVERT(char(64), HASHBYTES('SHA2_256', CONCAT(
    CAST('{"orderId":"' AS varchar(max)), LOWER(CONVERT(char(36), OrderId)), '","payments":[]}')), 2), PostingId
FROM #Sales;

INSERT dbo.AuditLog (Id, UserId, Action, Entity, EntityId, OldValues, NewValues, Workstation, CorrelationId, CreatedAtUtc)
SELECT NEWID(), @actor, 'Inventory.Adjust', 'Inventory', OpeningKey, '', '', 'Benchmark fixture', OpeningKey, @opening FROM #Sales
UNION ALL SELECT NEWID(), @actor, 'Order.Create', 'Order', OrderId, '', '', 'Benchmark fixture', CreateKey, SoldAt FROM #Sales
UNION ALL SELECT NEWID(), @actor, 'Order.Status', 'Order', OrderId, 'Draft', 'Completed', 'Benchmark fixture', CompleteKey, SoldAt FROM #Sales
UNION ALL SELECT NEWID(), @actor, 'Sale.Complete', 'Sale', PostingId, '', '', 'Benchmark fixture', CompleteKey, SoldAt FROM #Sales;

IF EXISTS (
    SELECT ProductId, WarehouseId, SUM(Quantity) AS Qty FROM dbo.StockMovements GROUP BY ProductId, WarehouseId
    EXCEPT SELECT ProductId, WarehouseId, QuantityOnHand FROM dbo.Inventory
) OR EXISTS (
    SELECT p.Id, p.Amount FROM dbo.Postings p
    EXCEPT SELECT l.PostingId, l.Amount FROM dbo.Ledger l
) OR EXISTS (
    SELECT l.Id, l.Total, l.Posted FROM dbo.OrderLines l
    EXCEPT SELECT l.OrderLineId, l.Net + l.Tax, l.Quantity FROM dbo.PostingLines l
)
    THROW 51003, 'Benchmark fixture did not reconcile.', 1;
COMMIT;
