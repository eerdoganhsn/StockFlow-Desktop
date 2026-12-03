using StockFlow.Application;
using StockFlow.Domain;
using StockFlow.Infrastructure;

namespace StockFlow.Desktop;

public sealed partial class ShellViewModel
{
    private async Task WarehousePage(string search)
    {
        switch (_page)
        {
            case "Inventory report":
                await InventoryAnalytics(search);
                break;
            case "Transfers":
                var warehouses = (await _catalog.Choices("Warehouses")).ToDictionary(x => x.Id, x => x.Name);
                Show(await _queries.Records<Transfer>(Permission.Warehouse, search, _offset, warehouseId: _focusedWarehouse),
                    ["Reference", "Source", "Destination", "Status", "Created"], x => [x.Id, warehouses.GetValueOrDefault(x.SourceId),
                        warehouses.GetValueOrDefault(x.DestinationId), x.Status, x.CreatedAtUtc.ToLocalTime()]);
                Actions = [Action("New", CreateTransfer), Action("Approve", () => Transfer(TransferStatus.Approved)),
                    Action("Dispatch", () => Transfer(TransferStatus.InTransit)), Action("Receive", () => Transfer(TransferStatus.Completed)),
                    Action("Cancel", () => Transfer(TransferStatus.Cancelled)), Action("Export", TransferDocument, false)];
                break;
            case "Stocktaking":
                var names = (await _catalog.Choices("Warehouses")).ToDictionary(x => x.Id, x => x.Name);
                Show(await _queries.Records<StockCount>(Permission.Warehouse, search, _offset),
                    ["Reference", "Warehouse", "Status", "Created"], x => [x.Id, names.GetValueOrDefault(x.WarehouseId), x.Status, x.CreatedAtUtc.ToLocalTime()]);
                Actions = [Action("Start", StartCount), Action("Add unrecorded product", AddUnrecordedCountProduct), Action("Submit", SubmitCount), Action("Approve", () => FinalizeCount(false)),
                    Action("Cancel", () => FinalizeCount(true)), Action("Export", CountDocument, false)];
                break;
            case "Stock movements":
                Show(await _queries.Movements(search, _offset, _focusedWarehouse, ReadToken),
                    ["Created", "Product", "Warehouse", "Type", "Quantity", "Before", "After", "Unit cost", "Reference"],
                    x => [x.Movement.CreatedAtUtc.ToLocalTime(), x.Product, x.Warehouse, x.Movement.Type, x.Movement.Quantity,
                        x.Movement.Before, x.Movement.After, x.Movement.UnitCost, x.Movement.ReferenceId]);
                Actions = [];
                break;
            default:
                Show(await _queries.Inventory(search, _offset, _page == "Low stock alerts", _focusedWarehouse, ReadToken),
                    ["SKU", "Product", "Warehouse", "On hand", "Reserved", "Available", "Unit cost", "Value", "Currency"],
                    x => [x.Sku, x.Product, x.Warehouse, x.OnHand, x.Reserved, x.Available, x.Cost, x.Value, x.Currency]);
                var actions = new List<ToolbarAction>();
                if (Has(Permission.Warehouse) && _page == "Stock overview")
                {
                    actions.Add(Action("Adjust stock", Adjust));
                    actions.Add(Action("Opening stock template", async () => await SaveFile(await _documents.BatchTemplate(ImportKind.OpeningStock), ".xlsx"), false));
                    actions.Add(Action("Import opening stock", () => ImportBatch(ImportKind.OpeningStock)));
                }
                if (_user is { } user && Authorization.CanReadInventoryReport(user.Permissions))
                    actions.Add(Action("Export", async () => await SaveFile(await _documents.Inventory(search, lowOnly: _page == "Low stock alerts", warehouseId: _focusedWarehouse)), false));
                Actions = actions.ToArray();
                break;
        }
    }

    private async Task Adjust()
    {
        var products = await _catalog.Choices("Products");
        var warehouses = await _catalog.Choices("Warehouses");
        var selected = SelectedRow?.Item as StockRow;
        var f = Form("Adjust stock", "Enter a positive or negative quantity. An optional cost applies to inbound stock.",
            FormField.Pick("Product", products, products.FirstOrDefault(x => x.Id == selected?.ProductId)),
            FormField.Pick("Warehouse", warehouses, warehouses.FirstOrDefault(x => x.Id == selected?.WarehouseId)),
            FormField.Entry("Quantity"), FormField.Entry("Unit cost"), FormField.Entry("Reason"));
        if (f is null)
            return;
        var product = f[0].Value<Choice>().Id;
        var warehouse = f[1].Value<Choice>().Id;
        var quantity = f[2].Decimal();
        decimal? cost = string.IsNullOrWhiteSpace(f[3].Text) ? null : f[3].Decimal();
        var note = f[4].Text;
        await Execute("Adjustment", new { product, warehouse, quantity, cost, note }, key =>
            _stock.Adjust(key, product, warehouse, quantity, cost, note));
    }

    private async Task CreateTransfer()
    {
        var warehouses = await _catalog.Choices("Warehouses");
        var f = Form("Transfers", "", FormField.Pick("Source", warehouses), FormField.Pick("Destination", warehouses));
        if (f is null)
            return;
        var source = f[0].Value<Choice>().Id;
        var destination = f[1].Value<Choice>().Id;
        var lines = await BuildLines(null);
        if (lines.Count == 0)
            return;
        var items = lines.Select(x => new QuantityInput(x.ProductId, x.Quantity)).ToArray();
        await Execute("CreateTransfer", new { source, destination, items }, key => _warehouse.CreateTransfer(key, source, destination, items));
    }

    private async Task Transfer(TransferStatus status)
    {
        var id = Require<StockFlow.Domain.Transfer>().Id;
        if (Confirm($"Change this transfer to {status}?"))
            await Execute("Transfer", new { id, status }, key => _warehouse.TransitionTransfer(key, id, status));
    }

    private async Task StartCount()
    {
        var f = Form("Start stock count", "", FormField.Pick("Warehouse", await _catalog.Choices("Warehouses")));
        if (f is not null)
        {
            var id = f[0].Value<Choice>().Id;
            await Execute("StartCount", id, key => _warehouse.StartCount(key, id));
        }
    }

    private async Task AddUnrecordedCountProduct()
    {
        var countId = Require<StockCount>().Id;
        var fields = Form("Add unrecorded product", "Use this for items physically present with no inventory balance at this warehouse.",
            FormField.Pick("Product", await _catalog.Choices("Products")));
        if (fields is not null)
        {
            var productId = fields[0].Value<Choice>().Id;
            await Execute("Count.AddUnrecorded", new { countId, productId }, key => _warehouse.AddUnrecordedCountProduct(key, countId, productId));
        }
    }

    private async Task SubmitCount()
    {
        var count = await _queries.Count(Require<StockCount>().Id);
        var products = (await _catalog.Choices("Products")).ToDictionary(x => x.Id, x => x.Name);
        var f = Form("Submit count", "Enter the physically counted quantities for every product.", count.Lines.Select(x =>
            FormField.Number($"{products.GetValueOrDefault(x.ProductId, x.ProductId.ToString())} · {L("Expected")} {x.Expected:0.####}")).ToArray());
        if (f is null)
            return;
        var lines = count.Lines.Select((line, index) => new QuantityInput(line.Id, f[index].Decimal())).ToArray();
        await Execute("SubmitCount", new { count.Id, lines }, key => _warehouse.SubmitCount(key, count.Id, lines));
    }

    private async Task FinalizeCount(bool cancel)
    {
        var id = Require<StockCount>().Id;
        if (!cancel)
        {
            var count = await _queries.Count(id);
            var products = (await _catalog.Choices("Products")).ToDictionary(x => x.Id, x => x.Name);
            var changes = count.Lines.Where(x => x.Counted.HasValue && x.Counted != x.Expected).Select(x =>
                FormField.Entry(products.GetValueOrDefault(x.ProductId, x.ProductId.ToString()),
                    $"{x.Expected:0.####} → {x.Counted:0.####}", true)).ToArray();
            if (Form("Approve count", L("Review the discrepancies before posting stock adjustments."), changes) is null)
                return;
        }
        else if (!Confirm("Cancel this stock count?"))
            return;
        await Execute("FinalizeCount", new { id, cancel }, key => _warehouse.FinalizeCount(key, id, cancel));
    }

    private async Task TransferDocument()
    {
        var transfer = await _queries.Transfer(Require<StockFlow.Domain.Transfer>().Id);
        var products = (await _catalog.Choices("Products")).ToDictionary(x => x.Id, x => x.Name);
        var warehouses = (await _catalog.Choices("Warehouses")).ToDictionary(x => x.Id, x => x.Name);
        await SaveFile(new ExportTable($"Transfer {transfer.Id}\n{warehouses.GetValueOrDefault(transfer.SourceId)} → {warehouses.GetValueOrDefault(transfer.DestinationId)} · {transfer.Status}",
            ["Product", "Quantity", "Unit cost"], transfer.Lines.Select(x => new object?[]
                { products.GetValueOrDefault(x.ProductId, x.ProductId.ToString()), x.Quantity, x.Cost }).ToArray()));
    }

    private async Task CountDocument()
    {
        var count = await _queries.Count(Require<StockCount>().Id);
        var products = (await _catalog.Choices("Products")).ToDictionary(x => x.Id, x => x.Name);
        await SaveFile(new ExportTable($"Stock count {count.Id} · {count.Status}", ["Product", "Expected", "Counted", "Difference"],
            count.Lines.Select(x => new object?[] { products.GetValueOrDefault(x.ProductId, x.ProductId.ToString()),
                x.Expected, x.Counted, x.Counted - x.Expected }).ToArray()));
    }
}
