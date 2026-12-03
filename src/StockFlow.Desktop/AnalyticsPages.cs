using StockFlow.Application;
using StockFlow.Domain;
using StockFlow.Infrastructure;

namespace StockFlow.Desktop;

public sealed partial class ShellViewModel
{
    private TradeAnalysis _salesAnalysis;
    private TradeAnalysis _purchaseAnalysis;
    private InventoryAnalysis _inventoryAnalysis;
    private TradeFilter _salesFilter = new();
    private TradeFilter _purchaseFilter = new();
    private TradeFilter _inventoryFilter = new();
    private DateTime ReportStart => DateTime.SpecifyKind(_start, DateTimeKind.Utc);
    private DateTime ReportEnd => DateTime.SpecifyKind(_end.AddDays(1), DateTimeKind.Utc);

    private async Task TradeAnalytics(OrderKind kind, string search)
    {
        var sales = kind == OrderKind.Sale;
        var filter = sales ? _salesFilter : _purchaseFilter;
        var analysis = sales ? _salesAnalysis : _purchaseAnalysis;
        var options = new List<ToolbarAction>
        {
            Action("Filter dates", SetDates), Action("Filter records", () => SetReportFilter(kind, false)),
            Action("Report type", () => SetTradeAnalysis(kind))
        };
        if (analysis == TradeAnalysis.Detail)
        {
            Show(await _queries.Report(kind, ReportStart, ReportEnd, search, _offset, ReadToken, filter: filter),
                ["Created", "Document", "Product", "Warehouse", "Type", "Quantity", "Net", "Tax", "Unit cost", "Currency"],
                x => [x.Date, x.Document, x.Product, x.Warehouse, x.Kind, x.Quantity, x.Net, x.Tax, x.Cost, x.Currency]);
            options.Add(Action("Export", async () =>
                await SaveFile(await _documents.TradeReport(kind, ReportStart, ReportEnd, search, filter: filter)), false));
        }
        else
        {
            var report = await _documents.TradeSummary(kind, analysis, filter, ReportStart, ReportEnd, ReadToken);
            report = FilterTable(report, search);
            ShowReport(report);
            options.Add(Action("Export", () => SaveFile(report), false));
        }
        Actions = options.ToArray();
    }

    private async Task InventoryAnalytics(string search)
    {
        var table = await _documents.InventorySummary(_inventoryAnalysis, _inventoryFilter, ReportStart, ReportEnd, search, ReadToken);
        ShowReport(table);
        Actions = [Action("Filter dates", SetDates), Action("Filter records", () => SetReportFilter(OrderKind.Sale, true)),
            Action("Report type", SetInventoryAnalysis), Action("Export", () => SaveFile(table), false)];
    }

    private void ShowReport(ExportTable report)
    {
        var items = report.Rows.Skip(_offset).Take(51).ToArray();
        Show(new Page<object?[]>(items.Take(50).ToArray(), _offset, items.Length > 50), report.Headers, row => row);
    }

    private static ExportTable FilterTable(ExportTable table, string search) => search.Length == 0 ? table : table with
    {
        Rows = table.Rows.Where(row => row.Any(value => value?.ToString()?.Contains(search, StringComparison.OrdinalIgnoreCase) == true)).ToArray()
    };

    private Task SetTradeAnalysis(OrderKind kind)
    {
        var sales = kind == OrderKind.Sale;
        var types = Enum.GetValues<TradeAnalysis>().Where(x => sales ? x != TradeAnalysis.PendingPurchases
            : x != TradeAnalysis.GrossProfit).ToArray();
        var labels = types.Select(x => L(x.ToString())).ToArray();
        var selected = L((sales ? _salesAnalysis : _purchaseAnalysis).ToString());
        var f = Form("Report type", "", FormField.Pick("Report type", labels, selected));
        if (f is not null)
        {
            var value = types[Array.IndexOf(labels, f[0].Value<string>())];
            if (sales)
                _salesAnalysis = value;
            else
                _purchaseAnalysis = value;
            _offset = 0;
        }
        return Task.CompletedTask;
    }

    private Task SetInventoryAnalysis()
    {
        var types = Enum.GetValues<InventoryAnalysis>();
        var labels = types.Select(x => L(x.ToString())).ToArray();
        var f = Form("Report type", "", FormField.Pick("Report type", labels, L(_inventoryAnalysis.ToString())));
        if (f is not null)
        {
            _inventoryAnalysis = types[Array.IndexOf(labels, f[0].Value<string>())];
            _offset = 0;
        }
        return Task.CompletedTask;
    }

    private async Task SetReportFilter(OrderKind kind, bool inventory)
    {
        var current = inventory ? _inventoryFilter : kind == OrderKind.Sale ? _salesFilter : _purchaseFilter;
        async Task<Choice[]> Choices(string field) => [new Choice(Guid.Empty, L("All")), .. await _queries.ReportOptions(field, kind, inventory: inventory)];
        var filters = new List<FormField>
        {
            Lookup("Product", await Choices("Product"), current.Product),
            Lookup("Category", await Choices("Category"), current.Category),
            Lookup("Warehouse", await Choices("Warehouse"), current.Warehouse)
        };
        if (!inventory)
        {
            filters.Add(Lookup(kind == OrderKind.Sale ? "Customer" : "Supplier", await Choices("Partner"), current.Partner));
            filters.Add(Lookup("Employee", await Choices("Employee"), current.Employee));
        }
        var f = Form("Filter records", "", filters.ToArray());
        if (f is null)
            return;
        var updated = new TradeFilter(Optional(f[0]), Optional(f[1]), Optional(f[2]),
            inventory ? null : Optional(f[3]), inventory ? null : Optional(f[4]));
        if (inventory)
            _inventoryFilter = updated;
        else if (kind == OrderKind.Sale)
            _salesFilter = updated;
        else
            _purchaseFilter = updated;
        _offset = 0;
    }
}
