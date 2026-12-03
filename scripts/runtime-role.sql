-- Run in the migrated StockFlow database using a DBA account.
-- Create the Windows/SQL login and mapped database user separately.
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF DATABASE_PRINCIPAL_ID(N'StockFlowRuntime') IS NULL
    CREATE ROLE StockFlowRuntime AUTHORIZATION dbo;

GRANT SELECT, INSERT, UPDATE ON dbo.Users TO StockFlowRuntime;
GRANT SELECT, INSERT, DELETE ON dbo.RoleGrants TO StockFlowRuntime;
GRANT SELECT, INSERT, UPDATE ON dbo.Products TO StockFlowRuntime;
GRANT SELECT, INSERT, UPDATE, DELETE ON dbo.ProductImages TO StockFlowRuntime;
GRANT SELECT, INSERT, UPDATE ON dbo.Categories TO StockFlowRuntime;
GRANT SELECT, INSERT, UPDATE ON dbo.Brands TO StockFlowRuntime;
GRANT SELECT, INSERT, UPDATE ON dbo.Units TO StockFlowRuntime;
GRANT SELECT, INSERT, UPDATE ON dbo.Warehouses TO StockFlowRuntime;
GRANT SELECT, INSERT, UPDATE ON dbo.Partners TO StockFlowRuntime;
GRANT SELECT, INSERT, UPDATE ON dbo.Inventory TO StockFlowRuntime;
GRANT SELECT, INSERT ON dbo.StockMovements TO StockFlowRuntime;
GRANT SELECT, INSERT, UPDATE ON dbo.Orders TO StockFlowRuntime;
GRANT SELECT, INSERT, UPDATE ON dbo.OrderLines TO StockFlowRuntime;
GRANT SELECT, INSERT ON dbo.Postings TO StockFlowRuntime;
GRANT SELECT, INSERT ON dbo.PostingLines TO StockFlowRuntime;
GRANT SELECT, INSERT ON dbo.Ledger TO StockFlowRuntime;
GRANT SELECT, INSERT ON dbo.AccountDocuments TO StockFlowRuntime;
GRANT SELECT ON dbo.AccountActivity TO StockFlowRuntime;
GRANT SELECT, INSERT, UPDATE ON dbo.Transfers TO StockFlowRuntime;
GRANT SELECT, INSERT, UPDATE ON dbo.TransferLines TO StockFlowRuntime;
GRANT SELECT, INSERT, UPDATE ON dbo.Counts TO StockFlowRuntime;
GRANT SELECT, INSERT, UPDATE ON dbo.CountLines TO StockFlowRuntime;
GRANT SELECT, INSERT ON dbo.Operations TO StockFlowRuntime;
GRANT SELECT, INSERT ON dbo.AuditLog TO StockFlowRuntime;
GRANT SELECT, INSERT, UPDATE ON dbo.Settings TO StockFlowRuntime;
GRANT SELECT, INSERT, UPDATE ON dbo.Notifications TO StockFlowRuntime;
GRANT SELECT, INSERT, DELETE ON dbo.NotificationReads TO StockFlowRuntime;

COMMIT;
-- ALTER ROLE StockFlowRuntime ADD MEMBER [YourMappedRuntimeUser];
