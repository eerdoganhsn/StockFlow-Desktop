using Microsoft.EntityFrameworkCore;
using StockFlow.Application;
using StockFlow.Domain;

namespace StockFlow.Infrastructure;

public sealed class WarehouseService(SqlWork work, StockEngine stock)
{
    public Task<Guid> CreateTransfer(Guid key, Guid source, Guid destination, IReadOnlyList<QuantityInput> items,
        CancellationToken ct = default) =>
        work.Command(Permission.Warehouse, key, "Transfer.Create", new { source, destination, items }, async (db, _) =>
        {
            if (source == destination || items.Count is 0 or > 100 || items.Select(x => x.Id).Distinct().Count() != items.Count)
                throw new BusinessRuleException("Select two different warehouses and add unique products.");
            await StockEngine.ActiveWarehouse(db, source, ct);
            await StockEngine.ActiveWarehouse(db, destination, ct);
            var transfer = new Transfer
            {
                SourceId = source,
                DestinationId = destination,
                CreatedAtUtc = work.Now,
                Status = TransferStatus.Draft
            };
            await StockEngine.LoadProducts(db, items.Select(x => x.Id).ToArray(), ct);
            foreach (var item in items)
            {
                await StockEngine.ValidateUnit(db, item.Id, item.Quantity, ct);
                transfer.Lines.Add(new TransferLine { TransferId = transfer.Id, ProductId = item.Id, Quantity = item.Quantity });
            }
            db.Transfers.Add(transfer);
            return transfer.Id;
        }, ct);

    public Task<Guid> TransitionTransfer(Guid key, Guid id, TransferStatus next, CancellationToken ct = default) =>
        work.Command(Permission.Warehouse, key, "Transfer.Transition", new { id, next }, async (db, actor) =>
        {
            var transfer = await db.Transfers.Include(x => x.Lines).SingleOrDefaultAsync(x => x.Id == id, ct)
                ?? throw new BusinessRuleException("Transfer was not found.");
            switch (transfer.Status, next)
            {
                case (TransferStatus.Draft, TransferStatus.Approved):
                    await StockEngine.ActiveWarehouse(db, transfer.SourceId, ct);
                    await StockEngine.ActiveWarehouse(db, transfer.DestinationId, ct);
                    var approvalBatch = await StockEngine.LoadMoves(db, transfer.SourceId, transfer.Lines.Select(x => x.ProductId).ToArray(), ct);
                    foreach (var line in transfer.Lines)
                        await Reserve(db, transfer, line, line.Quantity, key, actor.Id, ct, refreshNotice: true, approvalBatch);
                    break;
                case (TransferStatus.Approved, TransferStatus.InTransit):
                    var dispatchBatch = await StockEngine.LoadMoves(db, transfer.SourceId, transfer.Lines.Select(x => x.ProductId).ToArray(), ct);
                    foreach (var line in transfer.Lines)
                    {
                        await Reserve(db, transfer, line, -line.Quantity, key, actor.Id, ct);
                        line.Cost = await stock.Move(db, line.ProductId, transfer.SourceId, -line.Quantity,
                            null, MovementType.TransferOut, id, actor.Id, "", ct, dispatchBatch);
                    }
                    break;
                case (TransferStatus.InTransit, TransferStatus.Completed):
                    var receiptBatch = await StockEngine.LoadMoves(db, transfer.DestinationId, transfer.Lines.Select(x => x.ProductId).ToArray(), ct);
                    foreach (var line in transfer.Lines)
                        await stock.Move(db, line.ProductId, transfer.DestinationId, line.Quantity,
                            line.Cost, MovementType.TransferIn, id, actor.Id, "", ct, receiptBatch);
                    break;
                case (TransferStatus.Approved, TransferStatus.Cancelled):
                    foreach (var line in transfer.Lines)
                        await Reserve(db, transfer, line, -line.Quantity, key, actor.Id, ct, refreshNotice: true);
                    break;
                case (TransferStatus.Draft, TransferStatus.Cancelled):
                    break;
                default:
                    throw new BusinessRuleException("This transfer cannot change to the requested status.");
            }
            transfer.Status = next;
            await stock.Notify(db, "Transfer", id, next is TransferStatus.Approved or TransferStatus.InTransit,
                $"Transfer {id:N}: {next}.", ct);
            return id;
        }, ct);

    private async Task Reserve(StockFlowDb db, Transfer transfer, TransferLine line, decimal amount,
        Guid key, Guid actor, CancellationToken ct, bool refreshNotice = false, StockEngine.MoveBatch? batch = null)
    {
        var row = await db.Inventory.FindAsync([line.ProductId, transfer.SourceId], ct)
            ?? throw new BusinessRuleException("Insufficient available stock for transfer.");
        row.Reserve(amount, work.Now);
        db.StockMovements.Add(new StockMovement
        {
            ProductId = line.ProductId,
            WarehouseId = transfer.SourceId,
            Type = amount > 0 ? MovementType.Reservation : MovementType.ReservationRelease,
            Quantity = amount,
            Before = row.QuantityOnHand,
            After = row.QuantityOnHand,
            UnitCost = row.AverageUnitCost,
            ReferenceId = transfer.Id,
            ActorId = actor,
            CreatedAtUtc = work.Now,
            Description = $"Operation {key:N}"
        });
        if (refreshNotice)
            await stock.RefreshStockNotice(db, row, ct, batch);
    }

    public Task<Guid> StartCount(Guid key, Guid warehouseId, CancellationToken ct = default) =>
        work.Command(Permission.Warehouse, key, "Count.Start", warehouseId, async (db, _) =>
        {
            await StockEngine.ActiveWarehouse(db, warehouseId, ct);
            var inventory = await db.Inventory.AsNoTracking().Where(x => x.WarehouseId == warehouseId).Take(5001).ToListAsync(ct);
            if (inventory.Count > 5000)
                throw new BusinessRuleException("A count supports at most 5,000 inventory records.");
            var count = new StockCount { WarehouseId = warehouseId, CreatedAtUtc = work.Now, Status = CountStatus.InProgress };
            count.Lines.AddRange(inventory.Select(x => new CountLine
            {
                CountId = count.Id,
                ProductId = x.ProductId,
                Expected = x.QuantityOnHand,
                InventoryVersion = x.RowVersion
            }));
            db.Counts.Add(count);
            return count.Id;
        }, ct);

    public Task<Guid> AddUnrecordedCountProduct(Guid key, Guid countId, Guid productId, CancellationToken ct = default) =>
        work.Command(Permission.Warehouse, key, "Count.AddUnrecorded", new { countId, productId }, async (db, _) =>
        {
            var count = await FindCount(db, countId, ct);
            if (count.Status != CountStatus.InProgress || count.Lines.Count == 5000)
                throw new BusinessRuleException("Add products only before submitting an open count with fewer than 5,000 rows.");
            if (count.Lines.Any(x => x.ProductId == productId) ||
                await db.Inventory.AnyAsync(x => x.ProductId == productId && x.WarehouseId == count.WarehouseId, ct))
                throw new BusinessRuleException("The product already has a balance or count line. Restart the count if stock changed.");
            if (!await db.Products.AnyAsync(product => product.Id == productId && product.IsActive, ct))
                throw new BusinessRuleException("Select an active product.");
            db.CountLines.Add(new CountLine { CountId = countId, ProductId = productId, Expected = 0 });
            return countId;
        }, ct);

    public Task<Guid> SubmitCount(Guid key, Guid id, IReadOnlyList<QuantityInput> counts, CancellationToken ct = default) =>
        work.Command(Permission.Warehouse, key, "Count.Submit", new { id, counts }, async (db, _) =>
        {
            var count = await FindCount(db, id, ct);
            if (count.Status != CountStatus.InProgress || counts.Count == 0 || counts.Count != count.Lines.Count ||
                counts.Select(x => x.Id).Distinct().Count() != counts.Count)
                throw new BusinessRuleException("Enter a count for every line in an active session.");
            var quantities = counts.ToDictionary(x => x.Id, x => x.Quantity);
            var precisions = new Dictionary<Guid, int>();
            foreach (var productIds in count.Lines.Select(line => line.ProductId).Chunk(500))
            {
                var batch = await (from product in db.Products
                                   join unit in db.Units on product.UnitId equals (Guid?)unit.Id into units
                                   from unit in units.DefaultIfEmpty()
                                   where productIds.Contains(product.Id)
                                   select new { product.Id, Precision = unit == null ? 4 : unit.Precision }).ToListAsync(ct);
                foreach (var product in batch)
                    precisions.Add(product.Id, product.Precision);
            }
            foreach (var line in count.Lines)
            {
                if (!quantities.TryGetValue(line.Id, out var quantity) || quantity < 0)
                    throw new BusinessRuleException("Every counted quantity must be zero or greater.");
                if (quantity > 0)
                {
                    Rules.Quantity(quantity);
                    if (decimal.Round(quantity, precisions[line.ProductId]) != quantity)
                        throw new BusinessRuleException("A counted quantity exceeds the configured unit precision.");
                }
                line.Counted = quantity;
            }
            count.Status = CountStatus.AwaitingApproval;
            await stock.Notify(db, "Count", id, true, $"Stock count {id:N} is awaiting approval.", ct);
            return id;
        }, ct);

    public Task<Guid> FinalizeCount(Guid key, Guid id, bool cancel, CancellationToken ct = default) =>
        work.Command(Permission.Warehouse, key, "Count.Finalize", new { id, cancel }, async (db, actor) =>
        {
            var count = await FindCount(db, id, ct);
            if (count.Status != CountStatus.AwaitingApproval && !(cancel && count.Status == CountStatus.InProgress))
                throw new BusinessRuleException("Only an open count can be finalized.");
            if (!cancel)
            {
                await StockEngine.ActiveWarehouse(db, count.WarehouseId, ct);
                var inventory = await db.Inventory.Where(x => x.WarehouseId == count.WarehouseId)
                    .ToDictionaryAsync(x => x.ProductId, ct);
                if (inventory.Count != count.Lines.Count(x => x.InventoryVersion.Length > 0) || count.Lines.Any(x =>
                    x.InventoryVersion.Length == 0 ? inventory.ContainsKey(x.ProductId) :
                    !inventory.TryGetValue(x.ProductId, out var row) || !row.RowVersion.SequenceEqual(x.InventoryVersion)))
                    throw new BusinessRuleException("Inventory changed after this count started. Cancel and recount.");
                foreach (var line in count.Lines.Where(x => x.Counted != x.Expected))
                    await stock.Move(db, line.ProductId, count.WarehouseId, line.Counted!.Value - line.Expected,
                        null, MovementType.StocktakingAdjustment, id, actor.Id, "", ct);
            }
            count.Status = cancel ? CountStatus.Cancelled : CountStatus.Completed;
            await stock.Notify(db, "Count", id, false, "", ct);
            return id;
        }, ct);

    private static async Task<StockCount> FindCount(StockFlowDb db, Guid id, CancellationToken ct) =>
        await db.Counts.Include(x => x.Lines).SingleOrDefaultAsync(x => x.Id == id, ct)
        ?? throw new BusinessRuleException("Stock count was not found.");
}
