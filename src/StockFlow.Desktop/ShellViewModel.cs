using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiveChartsCore;
using LiveChartsCore.SkiaSharpView;
using Microsoft.Data.SqlClient;
using Microsoft.Win32;
using Serilog;
using StockFlow.Application;
using StockFlow.Domain;
using StockFlow.Infrastructure;

namespace StockFlow.Desktop;

public sealed record GridRow(object Item, object?[] Cells)
{
    public bool IsUnread => Item is NotificationRow { Read: false };
}
public sealed partial class NavigationItem(string key, string label, ICommand command) : ObservableObject
{
    public string Key { get; } = key;
    public string Label { get; } = label;
    public ICommand Command { get; } = command;
    [ObservableProperty] private bool _selected;
}
public sealed record NavigationGroup(string Title, NavigationItem[] Items);
public sealed record ToolbarAction(string Label, ICommand Command, bool Primary);
public sealed record Metric(string Label, string Value);

public sealed partial class ShellViewModel : ObservableObject
{
    private readonly IdentityService _identity;
    private readonly CatalogService _catalog;
    private readonly Queries _queries;
    private readonly TradeService _trade;
    private readonly StockEngine _stock;
    private readonly WarehouseService _warehouse;
    private readonly Documents _documents;
    private readonly BackupService _backup;
    private readonly IWorkspaceDialogs _dialogs;
    private SignedInUser? _user;
    private CompanySettings _companySettings = new();
    private string _page = "Dashboard";
    private int _offset;
    private bool _more;
    private bool _dark;
    private bool _retargeting;
    private DateTime _start = DateTime.UtcNow.Date.AddDays(-29);
    private DateTime _end = DateTime.UtcNow.Date;
    private CancellationTokenSource? _searchDelay;
    private CancellationTokenSource? _readCancellation;
    private CancellationToken ReadToken => _readCancellation?.Token ?? CancellationToken.None;
    private readonly Dictionary<string, WorkflowRequest> _pending = new();
    private sealed record WorkflowRequest(Guid Key, object Payload);

    public ShellViewModel(IdentityService identity, CatalogService catalog, Queries queries, TradeService trade,
        StockEngine stock, WarehouseService warehouse, Documents documents, BackupService backup, IWorkspaceDialogs? dialogs = null)
    {
        Localizer.Set(false);
        _identity = identity;
        _catalog = catalog;
        _queries = queries;
        _trade = trade;
        _stock = stock;
        _warehouse = warehouse;
        _documents = documents;
        _backup = backup;
        _dialogs = dialogs ?? new WorkspaceDialogs();
    }

    [ObservableProperty] private bool _signedIn;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanChangePosParties)), NotifyPropertyChangedFor(nameof(CanEditCart)),
        NotifyPropertyChangedFor(nameof(CanProcessCart)), NotifyPropertyChangedFor(nameof(CanAddCart))] private bool _busy;
    [ObservableProperty] private bool _canCancelRead;
    [ObservableProperty] private string _identityText = "";
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private bool _statusError;
    [ObservableProperty] private string _company = "StockFlow";
    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private string _userName = "";
    [ObservableProperty] private string _title = "Dashboard";
    [ObservableProperty] private string _group = "Overview";
    [ObservableProperty] private string _pageNumber = "";
    [ObservableProperty] private string _dateCaption = "";
    [ObservableProperty] private string _notificationLabel = "Notifications";
    [ObservableProperty] private NavigationGroup[] _navigation = [];
    [ObservableProperty] private ToolbarAction[] _actions = [];
    [ObservableProperty] private string[] _headers = [];
    [ObservableProperty] private IReadOnlyList<GridRow> _rows = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanAddCart))] private GridRow? _selectedRow;
    [ObservableProperty] private Metric[] _metrics = [];
    [ObservableProperty] private ISeries[] _series = [];
    [ObservableProperty] private Axis[] _xAxes = [];
    [ObservableProperty] private bool _isDashboard;
    [ObservableProperty] private bool _isPos;
    [ObservableProperty] private bool _isGrid;
    [ObservableProperty] private bool _isSettings;
    [ObservableProperty] private bool _isEmpty;
    [ObservableProperty] private bool _canPrevious;
    [ObservableProperty] private bool _canNext;
    [ObservableProperty] private bool _sidebar = true;
    [ObservableProperty] private IReadOnlyList<Choice> _posWarehouses = [];
    [ObservableProperty] private IReadOnlyList<Choice> _posCustomers = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanAddCart)), NotifyPropertyChangedFor(nameof(CanProcessCart))] private Choice? _posWarehouse;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanProcessCart))] private Choice? _posCustomer;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanEditCart))] private CartLine? _cartSelection;
    [ObservableProperty] private string _cartTotal = "";
    public ObservableCollection<CartLine> Cart { get; } = [];
    public string L(string key) => Localizer.T(key);
    public string SignInLabel => L("Sign in");
    public string IdentityLabel => L("Username or email");
    public string PasswordLabel => L("Password");
    public string SearchLabel => L("Search");
    public string SignOutLabel => L("Sign out");
    public string EmptyLabel => L("No records found");
    public string EmptyAdvice => _page == "Notifications" ? L("New notifications will appear here.") :
        string.IsNullOrWhiteSpace(SearchText) ? L("Records will appear here as they become available.") :
        L("Try a different search or clear the search field.");
    public string ScannerLabel => L("Scan barcode or enter product code");
    public string CartLabel => L("Current sale");
    public string CartEmptyLabel => L("Scan a barcode or add a product to start the sale.");
    public string EditCartLabel => L("Edit cart");
    public string PaymentHint => L("F2 Scan   ·   F4 Customer   ·   F8 Hold   ·   F9 Pay");
    public string TotalLabel => L("Total");
    public string SearchHelp => L("Search records (Ctrl+F)");
    public string ThemeLabel => L("Toggle light or dark theme");
    public string LanguageHelp => L("Change language");
    public string NavigationHelp => L("Toggle navigation");
    public string LoadingLabel => L("Working…");
    public string CustomerLabel => L("Customer");
    public string FindCustomerLabel => L("Find customer");
    public string WarehouseLabel => L("Warehouse");
    public string AddLabel => L("Add to cart");
    public string HoldLabel => L("Hold sale");
    public string CompleteLabel => L("Complete sale");
    public string RemoveLabel => L("Remove");
    public string RefreshLabel => L("Refresh");
    public string CancelReadLabel => L("Cancel");
    public string PreviousLabel => L("Previous");
    public string NextLabel => L("Next");
    public string ActivityLabel => L(_chart);
    public System.Windows.Markup.XmlLanguage UiCulture => System.Windows.Markup.XmlLanguage.GetLanguage(Localizer.Culture.IetfLanguageTag);
    public string LanguageLabel => Localizer.Turkish ? "EN" : "TR";

    private static readonly (string Group, (string Name, Permission Permission)[] Items)[] Sections =
    [
        ("Overview", [("Dashboard", Permission.View)]),
        ("Catalog", [("Products", Permission.View), ("Categories", Permission.View), ("Brands", Permission.View), ("Units", Permission.View)]),
        ("Inventory", [("Warehouses", Permission.View), ("Stock overview", Permission.View), ("Stock movements", Permission.View),
            ("Transfers", Permission.Warehouse), ("Stocktaking", Permission.Warehouse), ("Low stock alerts", Permission.View)]),
        ("Sales", [("Point of sale", Permission.Sell), ("Sales orders", Permission.Sell), ("Sales returns", Permission.SalesReturn),
            ("Customers", Permission.Sell)]),
        ("Purchasing", [("Purchase orders", Permission.Purchase), ("Purchase returns", Permission.Purchase), ("Suppliers", Permission.Purchase)]),
        ("Finance", [("Customer accounts", Permission.Finance), ("Supplier accounts", Permission.Finance),
            ("Payments", Permission.Finance), ("Documents", Permission.Sell)]),
        ("Analytics", [("Sales report", Permission.Reports), ("Purchase report", Permission.Reports), ("Inventory report", Permission.Reports),
            ("Financial report", Permission.Finance)]),
        ("Administration", [("Users", Permission.Users), ("Roles and permissions", Permission.Roles),
            ("Audit log", Permission.Audit), ("Backup and verification", Permission.Backup), ("Settings", Permission.Settings)])
    ];

    private bool Has(Permission permission) => _user?.Permissions.Contains(permission) == true;
    private bool CanOpen(string key, Permission permission) => _user is { } user && key switch
    {
        "Sales report" => Authorization.CanReadSalesReport(user.Permissions),
        "Purchase report" => Authorization.CanReadPurchaseReport(user.Permissions),
        "Inventory report" => Authorization.CanReadInventoryReport(user.Permissions),
        _ => Has(permission)
    };

    private void SetNavigation(bool rebuild = false)
    {
        if (rebuild || Navigation.Length == 0)
            Navigation = Sections.Select(section => new NavigationGroup(L(section.Group), section.Items.Where(x => CanOpen(x.Name, x.Permission))
                .Select(x => new NavigationItem(x.Name, L(x.Name), new AsyncRelayCommand(() => Navigate(x.Name))))
                .ToArray())).Where(section => section.Items.Length > 0).ToArray();
        foreach (var item in Navigation.SelectMany(x => x.Items))
            item.Selected = item.Key == _page;
        Title = L(_page);
        Group = L(Sections.FirstOrDefault(x => x.Items.Any(e => e.Name == _page)).Group ?? "Workspace");
    }

    [RelayCommand]
    private Task SignIn(string? password) => Guard(async () =>
    {
        _user = await _identity.Login(IdentityText, password ?? "");
        UserName = _user.Name;
        try
        {
            _companySettings = await _queries.Company();
            Company = _companySettings.Name;
            if (Localizer.Turkish != (_companySettings.Language == "tr"))
                SetLanguage(_companySettings.Language == "tr");
            UpdateUserTooltip();
            await OpenPage("Dashboard");
        }
        catch
        {
            ClearSession();
            throw;
        }
        SignedIn = true;
    });

    [RelayCommand]
    private void SignOut()
    {
        if (Busy)
            return;
        ClearSession();
    }

    internal void CheckIdle()
    {
        if (SignedIn && !Busy && _identity.ExpireIfIdle(_companySettings.SessionMinutes))
        {
            ClearSession();
            StatusError = true;
            Status = L("Your session has expired. Sign in again.");
        }
    }

    private void ClearSession()
    {
        _searchDelay?.Cancel();
        _identity.Logout();
        _user = null;
        SignedIn = false;
        ResetPageState();
        Navigation = [];
        Metrics = [];
        SettingsSections = [];
        Highlights = [];
        Series = [];
        UserName = "";
        UserTooltip = "";
        Company = "StockFlow";
        NotificationLabel = L("Notifications");
        PosCustomers = [];
        PosWarehouses = [];
        ClearCart();
        CartTotal = "";
        PosCustomer = null;
        PosWarehouse = null;
        _pending.Clear();
        StatusError = false;
        Status = "";
    }

    [RelayCommand] private void ToggleSidebar() => Sidebar = !Sidebar;

    [RelayCommand]
    private async Task ToggleLanguage()
    {
        if (Busy)
            return;
        SetLanguage(!Localizer.Turkish);
        if (SignedIn)
            await Guard(Load);
    }

    private void SetLanguage(bool turkish)
    {
        Localizer.Set(turkish);
        StatusError = false;
        Status = "";
        foreach (var label in new[] { nameof(SignInLabel), nameof(IdentityLabel), nameof(PasswordLabel), nameof(SearchLabel),
            nameof(SignOutLabel), nameof(EmptyLabel), nameof(CustomerLabel), nameof(FindCustomerLabel), nameof(WarehouseLabel), nameof(AddLabel), nameof(HoldLabel),
            nameof(CompleteLabel), nameof(RemoveLabel), nameof(RefreshLabel), nameof(CancelReadLabel), nameof(PreviousLabel), nameof(NextLabel),
            nameof(ActivityLabel), nameof(LanguageLabel), nameof(UiCulture), nameof(SubtitleLabel), nameof(EmptyAdvice),
            nameof(ScannerLabel), nameof(CartLabel), nameof(CartEmptyLabel), nameof(EditCartLabel), nameof(PaymentHint),
            nameof(TotalLabel), nameof(SearchHelp), nameof(ThemeLabel), nameof(LanguageHelp), nameof(NavigationHelp),
            nameof(LoadingLabel), nameof(HasCartLines) })
            OnPropertyChanged(label);
        SetNavigation(rebuild: true);
        UpdateUserTooltip();
        UpdateCartTotals();
    }

    private void UpdateUserTooltip() =>
        UserTooltip = _user?.PreviousLoginUtc is DateTime previous
            ? Localizer.Format($"{UserName} · {L("Change password")}\n{L("Last login")} {previous.ToLocalTime():g}")
            : $"{UserName} · {L("Change password")}";

    [RelayCommand]
    private void ToggleTheme()
    {
        _dark = !_dark;
        var dictionaries = System.Windows.Application.Current?.Resources.MergedDictionaries;
        if (dictionaries is not null)
        {
            if (_dark)
                dictionaries.Add(new ResourceDictionary { Source = DarkTheme });
            else if (dictionaries.FirstOrDefault(x => x.Source == DarkTheme) is { } dark)
                dictionaries.Remove(dark);
        }
        ApplyChartTheme();
    }

    private static readonly Uri DarkTheme = new("/StockFlow.Desktop;component/DarkTheme.xaml", UriKind.Relative);

    [RelayCommand] private Task Refresh() => GuardRead(Load);
    [RelayCommand] private void CancelRead() => _readCancellation?.Cancel();
    [RelayCommand] private Task Previous() => GuardRead(async () => { if (_offset > 0) _offset -= 50; await Load(); });
    [RelayCommand] private Task Next() => GuardRead(async () => { if (_more) _offset += 50; await Load(); });
    [RelayCommand] private Task ShowNotifications() => Navigate("Notifications");
    [RelayCommand] private Task SearchAll() => GuardRead(() => OpenPage("Search results", SearchText.Trim()));

    private Task Navigate(string page) => GuardRead(() => OpenPage(page));

    private Guid? _focusedWarehouse;

    private async Task OpenPage(string page, string search = "", Guid? warehouseId = null)
    {
        _searchDelay?.Cancel();
        if (_page != page)
            ResetPageState();
        _page = page;
        _focusedWarehouse = warehouseId;
        _offset = 0;
        _retargeting = true;
        SearchText = search;
        _retargeting = false;
        SelectedRow = null;
        await Load();
    }

    private void ResetPageState()
    {
        SelectedRow = null;
        Rows = [];
        Headers = [];
        Actions = [];
        PageNumber = "";
        IsEmpty = false;
        CanNext = false;
        CanPrevious = false;
        IsGrid = false;
        IsSettings = false;
        IsPos = false;
        IsDashboard = false;
        _more = false;
    }

    async partial void OnSearchTextChanged(string value)
    {
        if (!SignedIn || _retargeting || IsDashboard)
            return;
        _searchDelay?.Cancel();
        var delay = _searchDelay = new CancellationTokenSource();
        try
        {
            await Task.Delay(325, delay.Token);
            while (Busy)
                await Task.Delay(75, delay.Token);
            if (!delay.IsCancellationRequested)
                await GuardRead(async () => { _offset = 0; await Load(); });
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (ReferenceEquals(_searchDelay, delay))
                _searchDelay = null;
            delay.Dispose();
        }
    }

    [RelayCommand]
    private Task ChangePassword() => Guard(EditPassword);

    private async Task EditPassword()
    {
        var fields = Form("Change password", "", FormField.Secret("Current password"), FormField.Secret("New password"));
        if (fields is not null)
            await _identity.ChangePassword(fields[0].Text, fields[1].Text);
    }

    private Task GuardRead(Func<Task> action) => Guard(async () =>
    {
        using var cancellation = new CancellationTokenSource();
        _readCancellation = cancellation;
        CanCancelRead = true;
        try
        {
            await action();
            cancellation.Token.ThrowIfCancellationRequested();
        }
        finally
        {
            CanCancelRead = false;
            _readCancellation = null;
        }
    });

    private async Task Guard(Func<Task> action)
    {
        if (Busy)
            return;
        Busy = true;
        StatusError = false;
        Status = L("Working…");
        try
        {
            await action();
            Status = L("Ready");
        }
        catch (OperationCanceledException) { Status = L("Cancelled"); }
        catch (BusinessRuleException error)
        {
            if (SignedIn && !_identity.HasSession)
                ClearSession();
            StatusError = true;
            Status = L(error.Message);
        }
        catch (FluentValidation.ValidationException error)
        {
            StatusError = true;
            Status = string.Join(" ", error.Errors.Select(x => L(x.ErrorMessage)));
        }
        catch (SqlException error)
        {
            StatusError = true;
            Log.Warning("SQL operation failed with number {Number}", error.Number);
            Status = L("SQL Server could not complete the request. Check the connection and retry.");
        }
        catch (IOException)
        {
            StatusError = true;
            Status = L("The file could not be read or written. Check its location and format.");
        }
        catch (Exception error)
        {
            StatusError = true;
            Log.Error("Operation on {Page} failed with {ErrorType}", _page, error.GetType().Name);
            Status = L("The request could not be completed. Check your data and retry.");
        }
        finally { Busy = false; }
    }

    private async Task<Guid> Execute(string scope, object payload, Func<Guid, Task<Guid>> operation)
    {
        var fingerprint = System.Text.Json.JsonSerializer.Serialize(payload);
        if (!_pending.TryGetValue(scope, out var request) || !Equals(request.Payload, fingerprint))
            _pending[scope] = request = new WorkflowRequest(Guid.NewGuid(), fingerprint);
        var result = await operation(request.Key);
        _pending.Remove(scope);
        return result;
    }

    private static Window? Owner => System.Windows.Application.Current.MainWindow;

    private IReadOnlyList<FormField>? Form(string title, string description, params FormField[] fields) =>
        _dialogs.Edit(L(title), L(description), fields);

    private void ReadOnly(string title, string description, params FormField[] fields) =>
        _ = Form(title, description, fields);

    private bool Confirm(string text) => _dialogs.Confirm(Title, L(text));

    private T Require<T>() => SelectedRow?.Item is T item ? item : throw new BusinessRuleException("Select a row first.");
    private static FormField Pick<T>(string label, T selected) where T : struct, Enum =>
        FormField.Pick(label, Enum.GetValues<T>(), selected);
    private static FormField Active(bool active) => FormField.Pick("Active", new[] { true, false }, active);
    private ToolbarAction Action(string label, Func<Task> action, bool reload = true) =>
        new(L(label), new AsyncRelayCommand(() => Guard(async () => { await action(); if (reload) await Load(); })),
            label is "New" or "Record payment" or "Create backup" || label == "Edit" && _page == "Settings");

    private void Show<T>(Page<T> page, string[] headers, Func<T, object?[]> map)
    {
        _more = page.HasMore;
        var localizedHeaders = headers.Select(L).ToArray();
        if (!Headers.SequenceEqual(localizedHeaders))
            Headers = localizedHeaders;
        Rows = page.Items.Select(item => new GridRow(item!, map(item))).ToArray();
        PageNumber = page.Items.Count == 0 ? "0" : $"{page.Offset + 1:0}–{page.Offset + page.Items.Count:0}";
        CanPrevious = _offset > 0;
        CanNext = _more;
        IsEmpty = Rows.Count == 0;
        OnPropertyChanged(nameof(EmptyAdvice));
    }

    private void Plain<T>(IReadOnlyList<T> items, string[] headers, Func<T, object?[]> map) =>
        Show(new Page<T>(items, 0, false), headers, map);

    private async Task Load()
    {
        SetNavigation();
        IsDashboard = _page == "Dashboard";
        IsPos = _page == "Point of sale";
        IsSettings = _page == "Settings";
        IsGrid = !IsDashboard && !IsSettings;
        IsEmpty = false;
        NotificationLabel = $"{L("Notifications")} · {await _queries.Unread(ReadToken)}";
        DateCaption = Localizer.Format($"{_start:d} – {_end:d}");
        var search = SearchText.Trim();
        switch (_page)
        {
            case "Search results":
                Plain(await _queries.Search(search, ReadToken), ["Module", "Name", "Details"], item => [L(item.Module), item.Label, L(item.Detail)]);
                Actions = [Action("Open", () => { var item = Require<SearchResult>(); return OpenPage(item.Module, item.SearchText); }, false)];
                break;
            case "Dashboard":
                await Dashboard();
                break;
            case "Products":
            case "Point of sale":
                await ProductPage(search);
                break;
            case "Categories":
            case "Brands":
            case "Units":
            case "Warehouses":
            case "Customers":
            case "Suppliers":
                await RecordsPage(search);
                break;
            case "Stock overview":
            case "Low stock alerts":
            case "Stock movements":
            case "Transfers":
            case "Stocktaking":
            case "Inventory report":
                await WarehousePage(search);
                break;
            case "Sales orders":
            case "Purchase orders":
            case "Sales returns":
            case "Purchase returns":
            case "Documents":
                await OrdersPage(search);
                break;
            case "Sales report":
            case "Purchase report":
            case "Financial report":
            case "Customer accounts":
            case "Supplier accounts":
            case "Payments":
                await ReportPage(search);
                break;
            case "Users":
            case "Roles and permissions":
            case "Audit log":
            case "Settings":
            case "Backup and verification":
            case "Notifications":
                await AdminPage(search);
                break;
            default:
                throw new BusinessRuleException("This screen is unavailable.");
        }
    }

    private Task SetDates()
    {
        var options = new[] { "Today", "Last 7 days", "Last 30 days", "This month", "Custom" };
        var fields = Form("Filter dates", "Enter custom dates as YYYY-MM-DD.", FormField.Pick("Period", options, options[4]),
            FormField.Entry("From", _start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            FormField.Entry("To", _end.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
        if (fields is null)
            return Task.CompletedTask;
        var today = DateTime.UtcNow.Date;
        var period = fields[0].Value<string>();
        if (period == "Custom")
        {
            if (!DateTime.TryParseExact(fields[1].Text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start)
                || !DateTime.TryParseExact(fields[2].Text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var end)
                || end < start || (end - start).Days >= 366)
                throw new BusinessRuleException("Enter a date range of at most 366 days.");
            _start = start;
            _end = end;
        }
        else
        {
            _start = period switch
            {
                "Today" => today,
                "Last 7 days" => today.AddDays(-6),
                "Last 30 days" => today.AddDays(-29),
                _ => new DateTime(today.Year, today.Month, 1)
            };
            _end = today;
        }
        _offset = 0;
        return Task.CompletedTask;
    }

    private async Task SaveFile(ExportTable table, string? defaultFormat = null)
    {
        var dialog = new SaveFileDialog
        {
            FileName = "StockFlow",
            DefaultExt = defaultFormat ?? ".xlsx",
            Filter = defaultFormat switch
            {
                ".pdf" => "PDF document|*.pdf",
                ".xlsx" => "Excel workbook|*.xlsx",
                _ => "Excel workbook|*.xlsx|CSV file|*.csv|PDF document|*.pdf"
            }
        };
        if (_dialogs.Save(dialog) is { } path)
        {
            await Task.Run(() => Documents.Save(table, path));
            if (Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase) && Confirm("Open the saved PDF?"))
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
        }
    }
}
