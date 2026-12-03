using Microsoft.EntityFrameworkCore;
using StockFlow.Application;
using StockFlow.Domain;

namespace StockFlow.Infrastructure;

public sealed class StockEngine(SqlWork work)
{
    internal sealed record MoveBatch(Guid Warehouse, HashSet<Guid> Products)
    {
        public bool Contains(Guid product, Guid warehouse) => Warehouse == warehouse && Products.Contains(product);
    }

    internal static async Task LoadProducts(StockFlowDb db, Guid[] products, CancellationToken ct)
    {
        if (products.Length < 2)
            return;
        await db.Products.Where(x => products.Contains(x.Id)).LoadAsync(ct);
        var units = db.Products.Local.Where(x => x.UnitId.HasValue).Select(x => x.UnitId!.Value).Distinct().ToArray();
        if (units.Length > 0)
            await db.Units.Where(x => units.Contains(x.Id)).LoadAsync(ct);
    }

    internal static async Task<MoveBatch?> LoadMoves(StockFlowDb db, Guid warehouse, Guid[] products, CancellationToken ct)
    {
        if (products.Length < 2)
            return null;
        await LoadProducts(db, products, ct);
        await db.Inventory.Where(x => x.WarehouseId == warehouse && products.Contains(x.ProductId)).LoadAsync(ct);
        var keys = products.Select(product => StableKey(product, warehouse)).ToArray();
        await db.Notifications.Where(x => x.Kind == "Stock" && keys.Contains(x.ReferenceId)).LoadAsync(ct);
        return new MoveBatch(warehouse, products.ToHashSet());
    }

    public Task<Guid> Adjust(Guid key, Guid productId, Guid warehouseId, decimal quantity, decimal? cost,
        string reason, CancellationToken ct = default) =>
        work.Command(Permission.Warehouse, key, "Inventory.Adjust",
            new { productId, warehouseId, quantity, cost, reason }, async (db, actor) =>
        {
            await ActiveWarehouse(db, warehouseId, ct);
            await ValidateUnit(db, productId, Math.Abs(quantity), ct);
            await Move(db, productId, warehouseId, quantity, cost,
                quantity > 0 ? MovementType.AdjustmentIn : MovementType.AdjustmentOut, key, actor.Id,
                CatalogService.Required(reason, 500), ct);
            return key;
        }, ct);

    internal async Task<decimal> Move(StockFlowDb db, Guid productId, Guid warehouseId, decimal quantity,
        decimal? cost, MovementType type, Guid referenceId, Guid actorId, string note, CancellationToken ct, MoveBatch? batch = null)
    {
        var product = await db.Products.FindAsync([productId], ct) ?? throw new BusinessRuleException("Product was not found.");
        var row = batch?.Contains(productId, warehouseId) == true
            ? db.Inventory.Local.FindEntryUntyped([productId, warehouseId])?.Entity
            : await db.Inventory.FindAsync([productId, warehouseId], ct);
        if (row is null)
        {
            cost ??= product.PurchasePrice;
            row = new Inventory { ProductId = productId, WarehouseId = warehouseId };
            db.Inventory.Add(row);
        }
        var result = row.Adjust(quantity, cost, work.Now);
        db.StockMovements.Add(new StockMovement
        {
            ProductId = productId,
            WarehouseId = warehouseId,
            Type = type,
            Quantity = quantity,
            Before = result.Before,
            After = result.After,
            UnitCost = result.Cost,
            ReferenceId = referenceId,
            ActorId = actorId,
            Description = note,
            CreatedAtUtc = work.Now
        });
        await RefreshStockNotice(db, row, ct, batch);
        return result.Cost;
    }

    internal async Task RefreshStockNotice(StockFlowDb db, Inventory row, CancellationToken ct, MoveBatch? batch = null)
    {
        var product = await db.Products.FindAsync([row.ProductId], ct) ?? throw new BusinessRuleException("Product was not found.");
        var settings = db.Settings.Local.FirstOrDefault() ?? await db.Settings.FirstOrDefaultAsync(ct);
        var warehouse = await db.Warehouses.FindAsync([row.WarehouseId], ct);
        await Notify(db, "Stock", StableKey(row.ProductId, row.WarehouseId),
            (settings?.LowStockNotices ?? true) && product.IsActive && warehouse?.IsActive == true && row.Available <= product.MinimumStock,
            $"{product.Name}: {row.Available:0.####} units available in {warehouse?.Name}.", ct, row.ProductId, row.WarehouseId,
            alreadyLoaded: batch?.Contains(row.ProductId, row.WarehouseId) == true);
    }

    internal async Task Notify(StockFlowDb db, string kind, Guid id, bool active, string message, CancellationToken ct,
        Guid? productId = null, Guid? warehouseId = null, bool alreadyLoaded = false)
    {
        var row = db.Notifications.Local.FirstOrDefault(x => x.Kind == kind && x.ReferenceId == id);
        if (row is null && !alreadyLoaded)
            row = await db.Notifications.SingleOrDefaultAsync(x => x.Kind == kind && x.ReferenceId == id, ct);
        if (row is null && !active)
            return;
        if (row is null)
        {
            row = new Notification { Kind = kind, ReferenceId = id, CreatedAtUtc = work.Now };
            db.Notifications.Add(row);
        }
        else if (!row.Active && active)
        {
            db.NotificationReads.RemoveRange(await db.NotificationReads.Where(x => x.NotificationId == row.Id).ToListAsync(ct));
            row.CreatedAtUtc = work.Now;
        }
        row.Active = active;
        row.ProductId = productId;
        row.WarehouseId = warehouseId;
        row.Message = message;
    }

    private static Guid StableKey(Guid product, Guid warehouse)
    {
        var bytes = System.Security.Cryptography.SHA256.HashData([.. product.ToByteArray(), .. warehouse.ToByteArray()]);
        return new Guid(bytes.AsSpan(0, 16));
    }

    internal static async Task ActiveWarehouse(StockFlowDb db, Guid id, CancellationToken ct)
    {
        if (!await db.Warehouses.AnyAsync(x => x.Id == id && x.IsActive, ct))
            throw new BusinessRuleException("Select an active warehouse.");
    }

    internal static async Task<Product> ValidateUnit(StockFlowDb db, Guid productId, decimal quantity, CancellationToken ct)
    {
        Rules.Quantity(quantity);
        var product = await db.Products.FindAsync([productId], ct) ?? throw new BusinessRuleException("Product was not found.");
        if (product.UnitId is Guid unitId)
        {
            var unit = await db.Units.FindAsync([unitId], ct);
            if (unit is not null && decimal.Round(quantity, unit.Precision) != quantity)
                throw new BusinessRuleException($"Quantity for {product.Name} exceeds the configured unit precision.");
        }
        return product;
    }
}
