using Microsoft.EntityFrameworkCore;
using StockFlow.Application;
using StockFlow.Domain;

namespace StockFlow.Infrastructure;

public sealed record MovementRow(StockMovement Movement, string Product, string Warehouse);

public sealed partial class Queries
{
    public Task<Page<MovementRow>> Movements(string search, int offset, Guid? warehouseId = null, CancellationToken ct = default) =>
        work.Read(Permission.View, (db, _) =>
        {
            Guid? reference = Guid.TryParse(search, out var id) ? id : null;
            var rows = from move in db.StockMovements.AsNoTracking()
                       join product in db.Products.AsNoTracking() on move.ProductId equals product.Id
                       join warehouse in db.Warehouses.AsNoTracking() on move.WarehouseId equals warehouse.Id
                       where (!warehouseId.HasValue || warehouse.Id == warehouseId) &&
                             (search.Length == 0 || product.Sku.Contains(search) || product.Name.Contains(search) ||
                              warehouse.Code.Contains(search) || warehouse.Name.Contains(search) || move.ReferenceId == reference)
                       orderby move.CreatedAtUtc descending, move.Id
                       select new MovementRow(move, product.Sku + " · " + product.Name, warehouse.Name);
            return CatalogService.ToPage(rows, offset, ct);
        }, ct);
}
