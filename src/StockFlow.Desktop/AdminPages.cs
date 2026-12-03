using StockFlow.Application;
using StockFlow.Domain;
using StockFlow.Infrastructure;

namespace StockFlow.Desktop;

public sealed partial class ShellViewModel
{
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private SettingsSection[] _settingsSections = [];

    public sealed record SettingsSection(string Title, Metric[] Values);

    private AuditFilter _auditFilter = new();

    private async Task ReportPage(string search)
    {
        switch (_page)
        {
            case "Sales report":
            case "Purchase report":
                await TradeAnalytics(_page == "Sales report" ? OrderKind.Sale : OrderKind.Purchase, search);
                break;
            case "Payments":
                Show(await _queries.Payments(search, _offset, start: ReportStart, end: ReportEnd),
                    ["Created", "Document", "Partner", "Type", "Payment method", "Amount", "Currency"],
                    x => [x.CreatedAtUtc.ToLocalTime(), x.Document, x.Partner, x.Kind, x.Method, x.Amount, x.Currency]);
                Actions = [Action("Filter dates", SetDates), Action("Record payment", () => Payment(false)),
                    Action("Record refund", () => Payment(true)), Action("Reverse payment", ReversePayment),
                    Action("Export", async () => await SaveFile(await _documents.PaymentReport(search, ReportStart, ReportEnd)), false)];
                break;
            case "Financial report":
                var report = await _documents.TradeSummary(OrderKind.Sale, TradeAnalysis.GrossProfit, new TradeFilter(), ReportStart, ReportEnd);
                ShowReport(report);
                Actions = [Action("Filter dates", SetDates), Action("Export", () => SaveFile(report), false),
                    Action("Customer accounts", () => OpenPage("Customer accounts"), false),
                    Action("Supplier accounts", () => OpenPage("Supplier accounts"), false),
                    Action("Payments", () => OpenPage("Payments"), false)];
                break;
            default:
                var type = _page == "Supplier accounts" ? PartnerType.Supplier : PartnerType.Customer;
                Show(await _queries.Balances(type, search, _offset), [type.ToString(), "Currency", "Balance"],
                    x => [x.Partner, x.Currency, x.Balance]);
                Actions = [Action("Filter dates", SetDates), Action("Statement", Statement, false), Action("Record payment", () => Payment(false)),
                    Action("Record refund", () => Payment(true))];
                Actions = [.. Actions, Action("Post account entry", () => PostAccountEntry(type)),
                    Action("Export", async () => await SaveFile(await _documents.BalanceReport(type, search)), false)];
                break;
        }
    }

    private async Task Statement()
    {
        var selected = Require<BalanceRow>();
        var entries = await _documents.Statement(selected.PartnerId, selected.Currency, start: ReportStart, end: ReportEnd);
        await SaveFile(entries);
    }

    private async Task Payment(bool refund)
    {
        var selectedOrder = (SelectedRow?.Item as PaymentRow)?.OrderId;
        var selectedPartner = (SelectedRow?.Item as BalanceRow)?.PartnerId;
        PartnerType? type = _page switch { "Customer accounts" => PartnerType.Customer, "Supplier accounts" => PartnerType.Supplier, _ => null };
        var choices = await _queries.PaymentOrders(selectedPartner, refund, type: type);
        if (choices.Count == 0)
            throw new BusinessRuleException("There are no orders with a balance for this operation.");
        var f = Form(refund ? "Record refund" : "Record payment", "Record the amount already received or disbursed.",
            FormField.Pick("Document", choices, choices.FirstOrDefault(x => x.Id == selectedOrder)),
            Pick("Payment method", PaymentMethod.Cash), FormField.Entry("Amount"));
        if (f is null)
            return;
        var id = f[0].Value<Choice>().Id;
        var payment = new PaymentInput(f[1].Value<PaymentMethod>(), f[2].Decimal());
        await Execute("RecordPayment", new { id, payment, refund }, key => _trade.RecordPayment(key, id, payment, refund));
    }

    private async Task PostAccountEntry(PartnerType type)
    {
        var selected = SelectedRow?.Item as BalanceRow;
        var choices = await _queries.AccountChoices(type);
        var fields = Form("Post account entry", "Enter a positive amount for an obligation, or a negative amount for a credit. Use a corrective entry to reverse an error.",
            FormField.Pick(type.ToString(), choices, choices.FirstOrDefault(x => x.Id == selected?.PartnerId)),
            FormField.Entry("Currency", selected?.Currency ?? _companySettings.Currency),
            Pick("Type", AccountDocumentKind.OpeningBalance), FormField.Entry("Amount", 0m), FormField.Entry("Reason"));
        if (fields is null)
            return;
        var partnerId = fields[0].Value<Choice>().Id;
        var currency = fields[1].Text.Trim().ToUpperInvariant();
        var kind = fields[2].Value<AccountDocumentKind>();
        var amount = fields[3].Decimal();
        var reason = fields[4].Text;
        if (Confirm("Post this account entry?"))
            await Execute("Account.Post", new { partnerId, currency, kind, amount, reason },
                key => _queries.PostAccountDocument(key, partnerId, currency, kind, amount, reason));
    }

    private async Task ReversePayment()
    {
        var row = Require<PaymentRow>();
        if (row.Reversed || row.Kind is not (PostingKind.Payment or PostingKind.Refund))
            throw new BusinessRuleException("Select a payment or refund that has not been reversed.");
        var fields = Form("Reverse payment", $"{row.Document} · {row.Amount:N2} {row.Currency}", FormField.Entry("Reason"));
        if (fields is not null)
        {
            var reason = fields[0].Text;
            await Execute("Payment.Reverse", new { row.PostingId, reason }, key => _trade.ReversePayment(key, row.PostingId, reason));
        }
    }

    private async Task AdminPage(string search)
    {
        switch (_page)
        {
            case "Users":
                Show(await _queries.Users(search, _offset), ["Username", "Name", "Email", "Role", "Active", "Last login"],
                    x => [x.Username, x.Name, x.Email, x.Role, x.Active, x.LastLogin?.ToLocalTime()]);
                Actions = [Action("New", () => EditUser(null)), Action("Edit", () => EditUser(Require<UserRow>()))];
                break;
            case "Roles and permissions":
                Plain(Enum.GetValues<Role>(), ["Role"], x => [x]);
                Actions = [Action("Edit", EditPermissions)];
                break;
            case "Audit log":
                Show(await _queries.Audit(search, _offset, filter: _auditFilter), ["Created", "User", "Action", "Entity", "Reference", "Correlation"],
                    x => [x.CreatedAtUtc.ToLocalTime(), x.Actor, x.Action, x.Entity, x.EntityId, x.CorrelationId]);
                Actions = [Action("Details", AuditDetails, false), Action("Filter audit", AuditFilters)];
                break;
            case "Settings":
                var settings = await _queries.Company();
                Metric Setting(string key, string? value) => new(L(key), string.IsNullOrWhiteSpace(value) ? "—" : value);
                SettingsSections =
                [
                    new(L("Company"), [Setting("Name", settings.Name), Setting("Email", settings.Email), Setting("Phone", settings.Phone),
                        Setting("Address", settings.Address), Setting("Tax office", settings.TaxOffice), Setting("Tax number", settings.TaxNumber)]),
                    new(L("Defaults"), [Setting("Currency", settings.Currency), Setting("Language", settings.Language == "tr" ? "Türkçe" : "English"),
                        Setting("Session minutes", settings.SessionMinutes.ToString()), Setting("Default tax rate", $"{settings.DefaultTaxRate:0.##}%"),
                        Setting("Default payment method", L(settings.DefaultPaymentMethod.ToString())), Setting("Low stock notices", L(settings.LowStockNotices ? "Yes" : "No"))])
                ];
                Actions = [Action("Edit", EditSettings), Action("Company logo", EditLogo), Action("Change password", EditPassword, false)];
                break;
            case "Backup and verification":
                Show(await _queries.Backups(_offset), ["Created", "User", "Action", "File"],
                    x => [x.CreatedAtUtc.ToLocalTime(), x.Actor, x.Action, x.After]);
                Actions = [Action("Create backup", CreateBackup), Action("Verify backup", VerifyBackup)];
                break;
            default:
                Show(await _queries.Notifications(_offset), ["Created", "Type", "Message", "Read"],
                    x => [x.CreatedAtUtc.ToLocalTime(), x.Kind, x.Message, x.Read]);
                Actions = [Action("Details", NotificationDetails, false), Action("Mark read", () => _queries.MarkRead(Require<NotificationRow>().Id)),
                    Action("Mark all read", () => _queries.MarkRead(null)), Action("Open related module", OpenNotification, false)];
                if (Has(Permission.Finance))
                    Actions = [.. Actions, Action("Refresh overdue notices", () => _queries.RefreshDueNotices(_stock))];
                break;
        }
    }

    private Task NotificationDetails()
    {
        var row = Require<NotificationRow>();
        ReadOnly("Notifications", row.Message, FormField.Entry("Created", row.CreatedAtUtc.ToLocalTime(), true),
            FormField.Entry("Type", L(row.Kind), true), FormField.Entry("Read", L(row.Read ? "Yes" : "No"), true));
        return Task.CompletedTask;
    }

    private async Task OpenNotification()
    {
        var notice = Require<NotificationRow>();
        var page = notice.Kind switch
        {
            "Stock" => "Low stock alerts",
            "Transfer" when Has(Permission.Warehouse) => "Transfers",
            "Count" when Has(Permission.Warehouse) => "Stocktaking",
            "PurchaseReceipt" when Has(Permission.Purchase) => "Purchase orders",
            "Overdue" when Has(Permission.Finance) => "Customer accounts",
            "Backup" when Has(Permission.Backup) => "Backup and verification",
            _ => throw new BusinessRuleException("This notification has no accessible related module.")
        };
        var search = notice.Kind switch
        {
            "Transfer" or "Count" => notice.ReferenceId.ToString(),
            "PurchaseReceipt" => (await _queries.Order(notice.ReferenceId, OrderKind.Purchase)).Number,
            "Stock" when notice.ProductId is Guid productId => await _queries.ProductSkuForNotice(productId) ?? "",
            _ => ""
        };
        var customer = notice.Kind == "Overdue" ? await _queries.CustomerForNotice(notice.ReferenceId) : null;
        await OpenPage(page, customer?.Name ?? search, notice.WarehouseId);
        SelectedRow = customer is not null
            ? Rows.FirstOrDefault(row => row.Item is BalanceRow balance && balance.PartnerId == customer.Id)
            : Rows.FirstOrDefault();
    }

    private async Task EditUser(UserRow? row)
    {
        var roles = Enum.GetValues<Role>().Where(x => Has(Permission.Roles) || x is not (Role.SuperAdmin or Role.Admin)).ToArray();
        var f = Form("Users", row is null ? "Use at least 12 characters for the initial password." : "Leave password blank to keep the existing password.",
            FormField.Entry("Username", row?.Username), FormField.Entry("Email", row?.Email),
            FormField.Entry("Name", row?.Name), FormField.Pick("Role", roles, row?.Role ?? Role.Viewer),
            Active(row?.Active ?? true), FormField.Secret("Password"));
        if (f is not null)
            await _identity.SaveUser(row?.Id, f[0].Text, f[1].Text, f[2].Text, f[3].Value<Role>(), f[4].Value<bool>(), f[5].Text);
    }

    private async Task EditPermissions()
    {
        var role = Require<Role>();
        if (role == Role.SuperAdmin)
            throw new BusinessRuleException("SuperAdmin always has full permissions.");
        var grants = await _queries.Grants(role);
        var permissions = Enum.GetValues<Permission>();
        var f = Form("Roles and permissions", role.ToString(), permissions.Select(x =>
            FormField.Pick(x.ToString(), new[] { true, false }, grants.Contains(x))).ToArray());
        if (f is not null)
            await _identity.SetPermissions(role, permissions.Where((_, index) => f[index].Value<bool>()).ToHashSet());
    }

    private Task AuditFilters()
    {
        var f = Form("Filter audit", "Leave fields blank to remove filters. Enter dates in YYYY-MM-DD format.",
            FormField.Entry("User", _auditFilter.Actor), FormField.Entry("Entity", _auditFilter.Entity), FormField.Entry("Action", _auditFilter.Action),
            FormField.Entry("From", _auditFilter.Start?.ToString("yyyy-MM-dd")), FormField.Entry("To", _auditFilter.End?.AddDays(-1).ToString("yyyy-MM-dd")));
        if (f is null)
            return Task.CompletedTask;

        static DateTime? Parse(FormField field) => string.IsNullOrWhiteSpace(field.Text) ? null
            : DateTime.TryParseExact(field.Text, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var date)
                ? date : throw new BusinessRuleException("Enter a date in YYYY-MM-DD format.");

        var start = Parse(f[3]);
        var end = Parse(f[4])?.AddDays(1);
        if (end <= start)
            throw new BusinessRuleException("The end date must be on or after the start date.");
        _auditFilter = new AuditFilter(f[0].Text.Trim(), f[1].Text.Trim(), f[2].Text.Trim(), start, end);
        _offset = 0;
        return Task.CompletedTask;
    }

    private Task AuditDetails()
    {
        var row = Require<AuditRow>();
        ReadOnly("Audit log", row.Action, FormField.Entry("User", row.Actor, true),
            FormField.Entry("Before", row.Before, true), FormField.Entry("After", row.After, true),
            FormField.Entry("Reference", row.EntityId, true), FormField.Entry("Correlation", row.CorrelationId, true),
            FormField.Entry("Workstation", row.Workstation, true));
        return Task.CompletedTask;
    }

    private async Task EditSettings()
    {
        var row = await _queries.Company();
        var warehouses = await Options("Warehouses");
        var f = Form("Settings", "", FormField.Entry("Company", row.Name), FormField.Entry("Address", row.Address),
            FormField.Entry("Email", row.Email), FormField.Entry("Tax number", row.TaxNumber), FormField.Entry("Currency", row.Currency),
            FormField.Pick("Language", new[] { "en", "tr" }, row.Language), FormField.Entry("Session minutes", row.SessionMinutes),
            FormField.Entry("Phone", row.Phone), FormField.Entry("Tax office", row.TaxOffice),
            Lookup("Default warehouse", warehouses, row.DefaultWarehouseId), FormField.Entry("Default tax rate", row.DefaultTaxRate),
            Pick("Default payment method", row.DefaultPaymentMethod), FormField.Pick("Low stock notices", new[] { true, false }, row.LowStockNotices));
        if (f is null)
            return;
        var minutes = f[6].Decimal();
        if (minutes is < 1 or > 240 || minutes != decimal.Truncate(minutes))
            throw new BusinessRuleException("Enter a whole number from 1 to 240 for session minutes.");
        var updates = new CompanySettings
        {
            Name = f[0].Text,
            Address = f[1].Text,
            Email = f[2].Text,
            TaxNumber = f[3].Text,
            Currency = f[4].Text.Trim().ToUpperInvariant(),
            Language = f[5].Value<string>(),
            SessionMinutes = (int)minutes,
            Phone = f[7].Text,
            TaxOffice = f[8].Text,
            DefaultWarehouseId = Optional(f[9]),
            DefaultTaxRate = f[10].Decimal(),
            DefaultPaymentMethod = f[11].Value<PaymentMethod>(),
            LowStockNotices = f[12].Value<bool>()
        };
        await _queries.SaveCompany(updates);
        _companySettings = updates;
        Company = _companySettings.Name.Trim();
    }

    private async Task EditLogo()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "Images|*.png;*.jpg;*.jpeg" };
        if (dialog.ShowDialog(Owner) == true)
            await _queries.SetCompanyLogo(await Task.Run(() => NormalizeImage(dialog.FileName)));
    }

    private async Task CreateBackup()
    {
        if (Confirm("Create a new backup on the SQL Server host?"))
        {
            var name = await _backup.Backup();
            ReadOnly("Backup complete", "", FormField.Entry("File", name, true));
        }
    }

    private async Task VerifyBackup()
    {
        var f = Form("Verify backup", "The file name is relative to the configured directory on the SQL Server host.",
            FormField.Entry("File", (SelectedRow?.Item as AuditRow)?.After));
        if (f is not null)
        {
            var name = await _backup.Verify(f[0].Text);
            ReadOnly("Backup verified", "", FormField.Entry("File", name, true));
        }
    }
}
