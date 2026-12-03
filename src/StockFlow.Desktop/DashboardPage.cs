using CommunityToolkit.Mvvm.ComponentModel;
using LiveChartsCore;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using SkiaSharp;
using StockFlow.Application;
using StockFlow.Infrastructure;

namespace StockFlow.Desktop;

public sealed partial class ShellViewModel
{
    [ObservableProperty] private Axis[] _yAxes = [];
    [ObservableProperty] private bool _hasDashboardChart;
    [ObservableProperty] private bool _isChartEmpty;
    [ObservableProperty] private SolidColorPaint _chartTooltipText = new(SKColor.Parse("#191A1C"));
    [ObservableProperty] private SolidColorPaint _chartTooltipSurface = new(SKColors.White);
    [ObservableProperty] private DashboardSection[] _highlights = [];
    [ObservableProperty] private string _cartBreakdown = "";
    [ObservableProperty] private string _userTooltip = "";
    public string SubtitleLabel => L("Inventory and business management");

    private string _chart = "Daily sales";
    private static readonly string[] Charts = ["Daily sales", "Monthly revenue", "Monthly gross profit",
        "Sales by category", "Top-selling products", "Inventory distribution", "Purchase trends"];

    private string[] PermittedCharts()
    {
        var sales = Has(Permission.Sell) || Has(Permission.Finance);
        var profit = Has(Permission.Finance) || Has(Permission.Sell) && Has(Permission.SalesHistory);
        var stock = Has(Permission.Warehouse) || Has(Permission.Finance) || Has(Permission.Catalog);
        return Charts.Where(chart => chart switch
        {
            "Monthly gross profit" => profit,
            "Purchase trends" => Has(Permission.Purchase) || Has(Permission.Finance),
            "Inventory distribution" => stock,
            _ => sales
        }).ToArray();
    }

    private async Task Dashboard()
    {
        var day = DateTime.UtcNow.Date;
        var month = new DateTime(day.Year, day.Month, 1);
        var selectedFrom = DateTime.SpecifyKind(_start, DateTimeKind.Utc);
        var selectedTo = DateTime.SpecifyKind(_end.AddDays(1), DateTimeKind.Utc);
        var current = await _queries.Dashboard(selectedFrom, selectedTo, ReadToken);
        var monthly = selectedFrom == month && selectedTo == day.AddDays(1)
            ? new DashboardTradeData(current.Purchases, current.Sales)
            : await _queries.DashboardTrade(month, day.AddDays(1), ReadToken);
        string MoneyMap(IDictionary<string, decimal> values) => values.Count == 0 ? 0m.ToString("N2", Localizer.Culture)
            : string.Join("  /  ", values.Select(x => Localizer.Format($"{x.Value:N2} {x.Key}")));
        Metric M(string label, object value) => new(L(label), value.ToString() ?? "");
        var metrics = new List<Metric>
        {
            M("Today", MoneyMap(monthly.Sales.ToDictionary(x => x.Key, x => x.Value.Where(y => y.Date == day).Sum(y => y.Net)))),
            M("Monthly sales", MoneyMap(monthly.Sales.ToDictionary(x => x.Key, x => x.Value.Sum(y => y.Net)))),
            M("Monthly purchases", MoneyMap(monthly.Purchases)),
            M("Gross profit", MoneyMap(current.Sales.ToDictionary(x => x.Key, x => x.Value.Sum(y => y.Profit)))),
            M("Products", current.Products.ToString("N0", Localizer.Culture)), M("Stock units", current.Units.ToString("N0", Localizer.Culture)),
            M("Inventory value", MoneyMap(current.StockValue)), M("Low stock", current.Low), M("Out of stock", current.Empty),
            M("Customers", current.Customers), M("Receivables", MoneyMap(current.Receivables)), M("Payables", MoneyMap(current.Payables))
        };
        var charts = PermittedCharts();
        if (!charts.Contains(_chart))
            _chart = charts.FirstOrDefault() ?? "Dashboard";
        var restricted = new HashSet<string>();
        void HideUnless(bool allowed, params string[] labels)
        {
            if (!allowed)
                foreach (var label in labels)
                    restricted.Add(L(label));
        }
        HideUnless(Has(Permission.Sell) || Has(Permission.Finance), "Today", "Monthly sales", "Customers");
        HideUnless(charts.Contains("Monthly gross profit"), "Gross profit");
        HideUnless(charts.Contains("Inventory distribution"), "Inventory value");
        HideUnless(charts.Contains("Purchase trends"), "Monthly purchases");
        HideUnless(Has(Permission.Finance), "Receivables", "Payables");
        Metrics = metrics.Where(metric => !restricted.Contains(metric.Label)).ToArray();

        IReadOnlyList<ChartValue> points;
        string[] labels;
        if (charts.Length == 0)
        {
            labels = [];
            points = [];
        }
        else if (_chart == "Daily sales")
        {
            var dates = Enumerable.Range(0, (_end - _start).Days + 1).Select(number => _start.AddDays(number)).ToArray();
            labels = dates.Select(x => x.ToString("dd MMM", Localizer.Culture)).ToArray();
            points = current.Sales.SelectMany(values => values.Value.Select(x => new ChartValue(x.Date.ToString("dd MMM", Localizer.Culture), values.Key, x.Net))).ToArray();
        }
        else if (_chart is "Monthly revenue" or "Monthly gross profit")
        {
            points = current.Sales.SelectMany(currency => currency.Value
                .GroupBy(x => new DateTime(x.Date.Year, x.Date.Month, 1)).OrderBy(g => g.Key)
                .Select(g => new ChartValue(g.Key.ToString("MMM yyyy", Localizer.Culture), currency.Key,
                    g.Sum(x => _chart == "Monthly revenue" ? x.Net : x.Profit)))).ToArray();
            labels = points.Select(x => x.Label).Distinct().ToArray();
        }
        else
        {
            points = await _queries.DashboardChart(new ChartReport(selectedFrom, selectedTo, _chart), ReadToken);
            labels = points.Select(x => x.Label).Distinct().ToArray();
        }

        var colors = new[] { "#607AA4", "#7C8798", "#A88668", "#897999" };
        HasDashboardChart = charts.Length > 0;
        IsChartEmpty = points.Count == 0;
        Series = points.GroupBy(x => x.Series).OrderBy(x => x.Key).Select((series, index) =>
        {
            var totals = series.GroupBy(x => x.Label).ToDictionary(g => g.Key, g => g.Sum(x => x.Value));
            return (ISeries)new ColumnSeries<decimal>
            {
                Name = series.Key,
                Values = labels.Select(label => totals.GetValueOrDefault(label)).ToArray(),
                Fill = new SolidColorPaint(SKColor.Parse(colors[index % colors.Length])),
                MaxBarWidth = 31
            };
        }).ToArray();
        ApplyChartTheme(labels.Select(x => x.Length > 20 ? x[..18] + "…" : x).ToArray());
        OnPropertyChanged(nameof(ActivityLabel));
        Highlights = (await _queries.DashboardHighlights(ReadToken)).Select(x =>
            new DashboardSection(L(x.Label), x.Items.Length > 0 ? x.Items : [L("No records found")])).ToArray();
        Actions = charts.Length > 0 ? [Action("Filter dates", SetDates), Action("Chart", SelectChart)] : [];
    }

    private void ApplyChartTheme(IList<string>? labels = null)
    {
        ChartTooltipText = new SolidColorPaint(SKColor.Parse(_dark ? "#F4F4F6" : "#191A1C"));
        ChartTooltipSurface = new SolidColorPaint(SKColor.Parse(_dark ? "#303137" : "#FFFFFF"));
        labels ??= XAxes.FirstOrDefault()?.Labels;
        if (labels is null)
            return;
        var culture = Localizer.Culture;
        var axisText = SKColor.Parse(_dark ? "#D0D2D7" : "#585C63");
        var gridLine = SKColor.Parse(_dark ? "#414349" : "#E1E3E6");
        XAxes = [new Axis
        {
            Labels = labels,
            MinStep = Math.Max(1, labels.Count / 8),
            LabelsPaint = new SolidColorPaint(axisText),
            SeparatorsPaint = new SolidColorPaint(gridLine),
            LabelsRotation = _chart is "Sales by category" or "Top-selling products" or "Inventory distribution" ? 22 : 0
        }];
        YAxes = [new Axis
        {
            Labeler = value => value.ToString("0.##", culture),
            LabelsPaint = new SolidColorPaint(axisText),
            SeparatorsPaint = new SolidColorPaint(gridLine)
        }];
    }

    private Task SelectChart()
    {
        var charts = PermittedCharts();
        var choices = charts.Select(L).ToArray();
        var f = Form("Chart", "", FormField.Pick("Chart", choices, L(_chart)));
        if (f is not null)
            _chart = charts[Array.IndexOf(choices, f[0].Value<string>())];
        return Task.CompletedTask;
    }
}
