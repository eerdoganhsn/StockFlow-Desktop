using Microsoft.EntityFrameworkCore;
using StockFlow.Application;
using StockFlow.Domain;

namespace StockFlow.Infrastructure;

public enum ImportKind { Customers, Suppliers, OpeningStock }
public sealed record OpeningStockInput(Guid ProductId, Guid WarehouseId, decimal Quantity, decimal Cost, string Label);
public sealed record BatchImportRow(int Row, string Label, string Error, Partner? Partner = null, OpeningStockInput? Opening = null);

public sealed partial class Documents
{
    private static readonly string[] PartnerColumns = ["Code", "Name", "Contact", "Tax number", "Email", "Phone", "Address"];
    private static readonly string[] OpeningColumns = ["SKU", "Warehouse code", "Quantity", "Unit cost"];

    public async Task<ExportTable> BatchTemplate(ImportKind kind, CancellationToken ct = default)
    {
        await work.Read(ImportPermission(kind), (_, _) => Task.FromResult(true), ct);
        return new ExportTable(kind.ToString(), Columns(kind), []);
    }

    public Task<ExportTable> PartnerExport(PartnerType type, CancellationToken ct = default) =>
        work.Read(type == PartnerType.Customer ? Permission.Sell : Permission.Purchase, async (db, _) =>
        {
            var rows = await db.Partners.AsNoTracking().Where(x => x.Type == type)
                .OrderBy(x => x.Code).Take(10001).ToListAsync(ct);
            Limit(rows.Count);
            return new ExportTable(type.ToString(), PartnerColumns, rows.Select(x =>
                new object?[] { x.Code, x.Name, x.Contact, x.TaxNumber, x.Email, x.Phone, x.Address }).ToArray());
        }, ct);

    public async Task<IReadOnlyList<BatchImportRow>> PreviewBatch(ImportKind kind, string path, CancellationToken ct = default)
    {
        await work.Read(ImportPermission(kind), (_, _) => Task.FromResult(true), ct);
        var columns = Columns(kind);
        var rows = await Task.Run(() => ReadImportRows(path, columns, ct), ct);
        return await work.Read<IReadOnlyList<BatchImportRow>>(ImportPermission(kind), async (db, _) =>
        {
            var preview = new List<BatchImportRow>();
            var seenCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var seenStock = new HashSet<(Guid Product, Guid Warehouse)>();
            for (var index = 1; index < rows.Count; index++)
            {
                var row = rows[index];
                if (row.Length > 0 && row.All(string.IsNullOrWhiteSpace))
                    continue;
                var number = index + 1;
                var label = row.FirstOrDefault() ?? "";
                try
                {
                    if (row.Length != columns.Length)
                        throw new BusinessRuleException("Unexpected column count or formula cell.");
                    if (kind == ImportKind.OpeningStock)
                    {
                        if (!TryDecimal(row[2], out var quantity) || !TryDecimal(row[3], out var unitCost))
                            throw new BusinessRuleException("Enter numeric quantities and unit costs.");
                        var sku = CatalogService.Required(row[0], 64);
                        var code = CatalogService.Required(row[1], 64);
                        Rules.Price(unitCost);
                        Rules.Quantity(quantity);
                        var product = await db.Products.AsNoTracking().SingleOrDefaultAsync(x => x.Sku == sku && x.IsActive, ct)
                            ?? throw new BusinessRuleException("Active product was not found.");
                        var warehouse = await db.Warehouses.AsNoTracking().SingleOrDefaultAsync(x => x.Code == code && x.IsActive, ct)
                            ?? throw new BusinessRuleException("Active warehouse was not found.");
                        label = $"{sku} · {code}";
                        if (!seenStock.Add((product.Id, warehouse.Id)))
                            throw new BusinessRuleException("Duplicate product and warehouse in the file.");
                        await ValidateOpening(db, product.Id, warehouse.Id, quantity, ct);
                        preview.Add(new BatchImportRow(number, label, "", Opening: new OpeningStockInput(product.Id, warehouse.Id, quantity, unitCost, label)));
                    }
                    else
                    {
                        var type = kind == ImportKind.Customers ? PartnerType.Customer : PartnerType.Supplier;
                        var code = CatalogService.Required(row[0], 64);
                        if (!seenCodes.Add(code) || await db.Partners.AnyAsync(x => x.Type == type && x.Code == code, ct))
                            throw new BusinessRuleException("Duplicate account code.");
                        var partner = new Partner
                        {
                            Type = type,
                            Code = code,
                            Name = row[1],
                            Contact = row[2],
                            TaxNumber = row[3],
                            Email = row[4],
                            Phone = row[5],
                            Address = row[6]
                        };
                        CatalogService.NormalizePartner(partner, partner);
                        preview.Add(new BatchImportRow(number, $"{partner.Code} · {partner.Name}", "", Partner: partner));
                    }
                }
                catch (BusinessRuleException error)
                {
                    preview.Add(new BatchImportRow(number, label, error.Message));
                }
            }
            return preview;
        }, ct);
    }

    public Task<Guid> ImportBatch(Guid key, ImportKind kind, IReadOnlyList<BatchImportRow> rows,
        StockEngine stock, CancellationToken ct = default)
    {
        var payload = rows.Select(x => kind == ImportKind.OpeningStock
            ? new { x.Row, Value = System.Text.Json.JsonSerializer.Serialize(x.Opening) }
            : new { x.Row, Value = System.Text.Json.JsonSerializer.Serialize(x.Partner) }).ToArray();
        return work.Command(ImportPermission(kind), key, "Import.Batch", new { kind, payload }, async (db, actor) =>
        {
            if (rows.Count is 0 or > 1000 || rows.Any(x => x.Error.Length != 0))
                throw new BusinessRuleException("Resolve all import errors before saving.");
            if (kind != ImportKind.OpeningStock)
            {
                var type = kind == ImportKind.Customers ? PartnerType.Customer : PartnerType.Supplier;
                foreach (var row in rows)
                {
                    if (row.Partner is not { } input || input.Type != type)
                        throw new BusinessRuleException("Invalid partner row.");
                    var partner = new Partner { Id = input.Id, Type = type, CreatedAtUtc = work.Now };
                    CatalogService.NormalizePartner(partner, input);
                    db.Partners.Add(partner);
                    work.Audit(db, actor.Id, "Partner.Import", "Partner", partner.Id, key);
                }
            }
            else
            {
                var seen = new HashSet<(Guid, Guid)>();
                foreach (var row in rows)
                {
                    if (row.Opening is not { } input || !seen.Add((input.ProductId, input.WarehouseId)))
                        throw new BusinessRuleException("Opening stock rows require unique product and warehouse pairs.");
                    await StockEngine.ActiveWarehouse(db, input.WarehouseId, ct);
                    await ValidateOpening(db, input.ProductId, input.WarehouseId, input.Quantity, ct);
                    await stock.Move(db, input.ProductId, input.WarehouseId, input.Quantity, input.Cost,
                        MovementType.OpeningStock, key, actor.Id, "Opening stock import", ct);
                }
            }
            return key;
        }, ct);
    }

    private static async Task ValidateOpening(StockFlowDb db, Guid productId, Guid warehouseId, decimal quantity, CancellationToken ct)
    {
        var product = await StockEngine.ValidateUnit(db, productId, quantity, ct);
        if (!product.IsActive || await db.Inventory.AnyAsync(x => x.ProductId == productId && x.WarehouseId == warehouseId, ct))
            throw new BusinessRuleException("Opening stock requires an active product with no inventory history at that warehouse.");
    }

    private static Permission ImportPermission(ImportKind kind) => kind switch
    {
        ImportKind.Customers => Permission.Sell,
        ImportKind.Suppliers => Permission.Purchase,
        ImportKind.OpeningStock => Permission.Warehouse,
        _ => throw new BusinessRuleException("Invalid import type.")
    };

    private static string[] Columns(ImportKind kind) => kind == ImportKind.OpeningStock ? OpeningColumns : PartnerColumns;
}
