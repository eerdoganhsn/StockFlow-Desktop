using CommunityToolkit.Mvvm.Input;
using StockFlow.Application;
using StockFlow.Domain;
using StockFlow.Infrastructure;

namespace StockFlow.Desktop;

public sealed record CartLine(Guid ProductId, string Sku, string Name, decimal Quantity, decimal Price, decimal Discount,
    decimal TaxRate, string Currency)
{
    public decimal Total => Rules.LineTotals(Quantity, Price, Discount, TaxRate).Total;
}

public sealed partial class ShellViewModel
{
    private Guid? _heldOrder;
    private Choice? _heldCustomer;
    private Choice? _heldWarehouse;
    public bool CanChangePosParties => !Busy && _heldOrder is null;
    public bool HasCartLines => Cart.Count > 0;
    public bool CanEditCart => CanChangePosParties && CartSelection is not null;
    public bool CanAddCart => CanChangePosParties && PosWarehouse is not null && SelectedRow?.Item is Product;
    public bool CanProcessCart => !Busy && HasCartLines && PosCustomer is not null && PosWarehouse is not null;
    private int _savedCartVersion = -1;
    private int _cartVersion;

    private void CartChanged()
    {
        _cartVersion++;
        UpdateCartTotals();
    }

    private void UpdateCartTotals()
    {
        var totals = Cart.Select(x => Rules.LineTotals(x.Quantity, x.Price, x.Discount, x.TaxRate)).ToArray();
        CartBreakdown = Cart.Count == 0 ? "" :
            Localizer.Format($"{L("Subtotal")} {totals.Sum(x => x.Net):N2}  ·  {L("Tax")} {totals.Sum(x => x.Tax):N2}  ·  {L("Discount")} {Cart.Sum(x => x.Discount):N2}");
        var groups = Cart.GroupBy(x => x.Currency);
        CartTotal = Cart.Count == 0 ? 0m.ToString("N2", Localizer.Culture) :
            string.Join(" / ", groups.Select(g => Localizer.Format($"{g.Sum(x => x.Total):N2} {g.Key}")));
        OnPropertyChanged(nameof(HasCartLines));
        OnPropertyChanged(nameof(CanProcessCart));
    }

    [RelayCommand] private Task PosWarehouseChanged() => !IsPos || _refreshingPosChoices ? Task.CompletedTask : Guard(Load);
    private bool _refreshingPosChoices;

    [RelayCommand]
    private Task FindPosCustomer() => GuardRead(async () =>
    {
        if (!IsPos || _heldOrder is not null)
            return;
        var search = Form("Find customer", "Search by customer name or account code.", FormField.Entry("Search"));
        if (search is null)
            return;

        var matches = await _catalog.FindPosCustomers(search[0].Text, ReadToken);
        if (matches.Length == 0)
            throw new BusinessRuleException("No active customers match the search.");
        var selection = Form("Find customer", matches.Length == 100 ? "Showing up to 100 matches. Refine the search for more specific results." : "",
            FormField.Pick("Customer", matches, matches.Length == 1 ? matches[0] : matches.FirstOrDefault(x => x.Id == PosCustomer?.Id)));
        if (selection is null)
            return;

        var id = selection[0].Value<Choice>().Id;
        var options = await _catalog.PosCustomerChoices(id, ReadToken);
        var customer = options.FirstOrDefault(x => x.Id == id)
            ?? throw new BusinessRuleException("The selected customer is no longer active.");
        PosCustomers = options;
        PosCustomer = customer;
    });

    [RelayCommand]
    private Task AddCart() => Guard(() => AddProductToCart(Require<Product>(), false));

    [RelayCommand]
    private async Task Scan(string? input, CancellationToken ct)
    {
        var actor = _user?.Id;
        var barcode = (input ?? SearchText).Trim();
        if (!IsPos || actor is null || barcode.Length == 0)
            return;
        _searchDelay?.Cancel();
        while (Busy)
            await Task.Delay(50, ct);
        if (!IsPos || _user?.Id != actor)
            return;

        await Guard(async () =>
        {
            var exact = await _catalog.FindScannedProduct(barcode, ct);
            if (exact is not null)
            {
                await AddProductToCart(exact, true);
                if (input is not null)
                    return;
            }
            _retargeting = true;
            SearchText = barcode;
            _retargeting = false;
            _offset = 0;
            await Load();
        });
    }

    private async Task AddProductToCart(Product product, bool scanner)
    {
        if (_heldOrder is not null)
            throw new BusinessRuleException("Complete or cancel the resumed sale before changing the cart.");
        var warehouse = PosWarehouse ?? throw new BusinessRuleException("Select a warehouse first.");
        var current = Cart.FirstOrDefault(x => x.ProductId == product.Id);
        var available = (await _queries.StockForProducts(warehouse.Id, [product.Id])).SingleOrDefault()?.Available ?? 0;
        var quantity = (current?.Quantity ?? 0) + 1;
        var discount = current?.Discount ?? 0;
        if (!scanner)
        {
            var f = Form("Add to cart", $"{product.Name} · {available:0.####} {L("Available")}", FormField.Entry("Quantity", quantity),
                FormField.Entry("Discount", discount, !Has(Permission.Discount)));
            if (f is null)
                return;
            quantity = f[0].Decimal();
            discount = f[1].Decimal();
        }
        if (quantity > available || Cart.Any(x => x.Currency != product.Currency))
            throw new BusinessRuleException("Check available stock and use one currency per cart.");
        _ = Rules.LineTotals(quantity, product.SellingPrice, discount, product.TaxRate);
        var line = new CartLine(product.Id, product.Sku, product.Name, quantity, product.SellingPrice, discount, product.TaxRate, product.Currency);
        if (current is not null)
            Cart[Cart.IndexOf(current)] = line;
        else
            Cart.Add(line);
        CartSelection = line;
        CartChanged();
    }

    [RelayCommand]
    private Task EditCart() => Guard(async () =>
    {
        if (CartSelection is not { } line)
            throw new BusinessRuleException("Select a cart line.");
        if (_heldOrder is not null)
            throw new BusinessRuleException("Complete or cancel the resumed sale before changing the cart.");
        var warehouse = PosWarehouse ?? throw new BusinessRuleException("Select a warehouse first.");
        var available = (await _queries.StockForProducts(warehouse.Id, [line.ProductId])).SingleOrDefault()?.Available ?? 0;
        var f = Form("Edit cart", $"{line.Name} · {available:0.####} {L("Available")}",
            FormField.Entry("Quantity", line.Quantity), FormField.Entry("Discount", line.Discount, !Has(Permission.Discount)));
        if (f is null)
            return;
        var updated = line with { Quantity = f[0].Decimal(), Discount = f[1].Decimal() };
        if (updated.Quantity > available)
            throw new BusinessRuleException("Insufficient available stock.");
        _ = updated.Total;
        Cart[Cart.IndexOf(line)] = updated;
        CartSelection = updated;
        CartChanged();
    });

    [RelayCommand]
    private Task RemoveCart() => Guard(() =>
    {
        if (_heldOrder is not null)
            throw new BusinessRuleException("Complete or cancel the resumed sale before changing the cart.");
        if (CartSelection is { } line)
            Cart.Remove(line);
        CartChanged();
        return Task.CompletedTask;
    });

    [RelayCommand]
    private Task HoldCart() => Guard(async () =>
    {
        if (Cart.Count == 0)
            throw new BusinessRuleException("Add products before holding a sale.");
        _ = await SaveCartDraft();
        ClearCart();
        await Load();
    });

    [RelayCommand]
    private Task CompleteCart() => Guard(async () =>
    {
        if (Cart.Count == 0)
            throw new BusinessRuleException("Add products before completing the sale.");
        var total = Cart.Sum(x => x.Total);
        var payments = PaymentDialog(total);
        if (payments is null)
            return;
        var id = await SaveCartDraft();
        await CompleteSale(id, payments);
        ClearCart();
        await Load();
        if (Confirm("Save a PDF receipt?"))
            await SaveFile(await _documents.Order(id, OrderKind.Sale), ".pdf");
    });

    private async Task<Guid> SaveCartDraft()
    {
        if (_heldOrder is Guid id)
        {
            if (_savedCartVersion != _cartVersion)
                throw new BusinessRuleException("This sale has a saved draft.");
            return id;
        }
        var customer = PosCustomer ?? throw new BusinessRuleException("Select a customer.");
        var warehouse = PosWarehouse ?? throw new BusinessRuleException("Select a warehouse.");
        var input = new NewOrder(OrderKind.Sale, customer.Id, warehouse.Id,
            Cart.Select(x => new OrderItemInput(x.ProductId, x.Quantity, Discount: x.Discount,
                ExpectedUnitPrice: x.Price, ExpectedTaxRate: x.TaxRate, ExpectedCurrency: x.Currency)).ToArray());
        var result = await Execute("Cart.Create", input, key => _trade.Create(key, input));
        _savedCartVersion = _cartVersion;
        LockCart(result, customer, warehouse);
        return result;
    }

    private void LockCart(Guid id, Choice customer, Choice warehouse)
    {
        _heldOrder = id;
        _heldCustomer = customer;
        _heldWarehouse = warehouse;
        OnPropertyChanged(nameof(CanChangePosParties));
        OnPropertyChanged(nameof(CanEditCart));
        OnPropertyChanged(nameof(CanAddCart));
    }

    private void ClearCart()
    {
        _heldOrder = null;
        _heldCustomer = null;
        _heldWarehouse = null;
        OnPropertyChanged(nameof(CanChangePosParties));
        OnPropertyChanged(nameof(CanEditCart));
        OnPropertyChanged(nameof(CanAddCart));
        Cart.Clear();
        CartChanged();
    }

    private async Task CancelCart()
    {
        if (Cart.Count == 0 || !Confirm("Cancel this sale?"))
            return;
        if (_heldOrder is Guid id)
            await Execute("Cart.Cancel", id, key => _trade.ChangeDraft(key, id, OrderKind.Sale, true));
        ClearCart();
    }

    private IReadOnlyList<PaymentInput>? PaymentDialog(decimal total)
    {
        var f = _dialogs.Edit(L("Complete sale"), Localizer.Format($"{L("Total")} {total:N2}. {L("Enter zero in both amount fields for a credit sale.")}"),
            [Pick("Payment method", _companySettings.DefaultPaymentMethod), FormField.Entry("Amount", total),
                Pick("Second payment method", PaymentMethod.CardRecord), FormField.Entry("Second amount", 0)],
            fields =>
            {
                var first = fields[1].Decimal();
                var second = fields[3].Decimal();
                if (first < 0 || second < 0 || first > total || second > total - first)
                    throw new BusinessRuleException(L("Payments must be nonnegative and cannot exceed the sale total."));
            });
        if (f is null)
            return null;
        var a = f[1].Decimal();
        var b = f[3].Decimal();
        return new[] { new PaymentInput(f[0].Value<PaymentMethod>(), a), new PaymentInput(f[2].Value<PaymentMethod>(), b) }
            .Where(x => x.Amount != 0).ToArray();
    }

    private async Task CompleteSale(Guid id, IReadOnlyList<PaymentInput> payments) =>
        await Execute("Sale.Complete", new { id, payments }, key => _trade.CompleteSale(key, id, payments));

    private async Task OrdersPage(string search)
    {
        var kind = _page.StartsWith("Purchase", StringComparison.Ordinal) ? OrderKind.Purchase : OrderKind.Sale;
        var page = await _queries.Orders(kind, search, _offset, ReadToken, postedOnly: _page.EndsWith("returns", StringComparison.Ordinal));
        var details = await _queries.OrderDisplayInfo(kind, page.Items.Select(order => order.Id).ToArray(), ReadToken);
        Show(page, ["Document", "Created", kind == OrderKind.Sale ? "Customer" : "Supplier", "Total", "Currency", "Status", "Payment status"],
            x => [x.Number, x.CreatedAtUtc.ToLocalTime(), details.GetValueOrDefault(x.Id)?.Partner, details.GetValueOrDefault(x.Id)?.Total,
                x.Currency, x.Status, L(details.GetValueOrDefault(x.Id)?.PaymentStatus ?? "")]);
        var actions = new List<ToolbarAction>
        {
            Action("Details", () => OrderDetails(kind), false),
            Action("PDF", async () => await SaveFile(await _documents.Order(Require<TradeOrder>().Id, kind), ".pdf"), false)
        };
        if (kind == OrderKind.Sale)
            actions.Add(Action("Invoice PDF", async () => await SaveFile(await _documents.Order(Require<TradeOrder>().Id, kind, invoiceStyle: true), ".pdf"), false));
        if (_page.EndsWith("returns", StringComparison.Ordinal))
            actions.Add(Action("Return", () => ReturnOrder(kind)));
        else if (_page != "Documents")
        {
            actions.Insert(0, Action("New", () => CreateOrder(kind)));
            if (kind == OrderKind.Purchase)
            {
                actions.Add(Action("Send order", () => SetOrderStatus(kind, false)));
                actions.Add(Action("Receive", ReceiveOrder));
            }
            else
            {
                actions.Add(Action("Confirm sale", () => SetOrderStatus(kind, false)));
                actions.Add(Action("Resume sale", ResumeSale, false));
                actions.Add(Action("Complete sale", CompleteOrder));
            }
            actions.Add(Action("Cancel", () => SetOrderStatus(kind, true)));
        }
        Actions = actions.ToArray();
    }

    private async Task CreateOrder(OrderKind kind)
    {
        var partner = kind == OrderKind.Sale ? "Customers" : "Suppliers";
        var f = Form("New order", "", FormField.Pick(partner, await _catalog.Choices(partner)),
            FormField.Pick("Warehouse", await _catalog.Choices("Warehouses")));
        if (f is null)
            return;
        var lines = await BuildLines(kind);
        if (lines.Count == 0)
            return;
        var input = new NewOrder(kind, f[0].Value<Choice>().Id, f[1].Value<Choice>().Id, lines);
        await Execute("Order.Create", input, key => _trade.Create(key, input));
    }

    private async Task<IReadOnlyList<OrderItemInput>> BuildLines(OrderKind? kind)
    {
        var products = await _catalog.Choices("Products");
        var lines = new List<OrderItemInput>();
        do
        {
            var fields = new List<FormField> { FormField.Pick("Product", products), FormField.Entry("Quantity", 1) };
            if (kind == OrderKind.Purchase || kind == OrderKind.Sale && Has(Permission.Discount))
            {
                fields.Add(FormField.Entry("Unit price"));
                fields.Add(FormField.Entry("Discount", 0));
            }
            var f = Form("Add line", "Leave unit price blank to use the catalog price.", fields.ToArray());
            if (f is null)
                break;
            var product = f[0].Value<Choice>().Id;
            var quantity = f[1].Decimal();
            Rules.Quantity(quantity);
            decimal? price = f.Count > 2 && !string.IsNullOrWhiteSpace(f[2].Text) ? f[2].Decimal() : null;
            var discount = f.Count > 2 ? f[3].Decimal() : 0;
            lines.Add(new OrderItemInput(product, quantity, price, discount));
        }
        while (lines.Count < 100 && Confirm("Add another line?"));

        return lines;
    }

    private async Task OrderDetails(OrderKind kind)
    {
        var order = await _queries.Order(Require<TradeOrder>().Id, kind);
        var history = await _queries.Postings(order.Id, kind);
        ReadOnly("Details", $"{order.Number} · {order.Status} · {order.Currency}", [
            .. order.Lines.Select(x => FormField.Entry(x.ProductName, $"{x.Quantity:0.####} × {x.UnitPrice:N2} · {L("Total")} {x.Total:N2}", true)),
            .. history.Select(x => FormField.Entry($"{x.Kind} · {x.CreatedAtUtc.ToLocalTime():g}", $"{x.Amount:N2} {order.Currency} · {x.Note}", true))]);
    }

    private async Task SetOrderStatus(OrderKind kind, bool cancel)
    {
        var id = Require<TradeOrder>().Id;
        if (Confirm(cancel ? "Cancel this order?" : kind == OrderKind.Sale ? "Confirm this sale?" : "Send this purchase order?"))
            await Execute("Order.Status", new { id, kind, cancel }, key => _trade.ChangeDraft(key, id, kind, cancel));
    }

    private async Task CompleteOrder()
    {
        var order = await _queries.Order(Require<TradeOrder>().Id, OrderKind.Sale);
        var payments = PaymentDialog(order.Lines.Sum(x => x.Total));
        if (payments is not null)
            await CompleteSale(order.Id, payments);
    }

    private async Task ResumeSale()
    {
        var order = await _queries.Order(Require<TradeOrder>().Id, OrderKind.Sale);
        if (order.Status is not (OrderStatus.Draft or OrderStatus.Ordered or OrderStatus.Confirmed) || Cart.Count > 0)
            throw new BusinessRuleException("Select a held sale and empty the current cart first.");
        await OpenPage("Point of sale");
        var customer = PosCustomers.FirstOrDefault(x => x.Id == order.PartnerId)
            ?? await _catalog.PosCustomer(order.PartnerId, ReadToken)
            ?? new Choice(order.PartnerId, L("Unavailable customer"));
        var warehouse = PosWarehouses.FirstOrDefault(x => x.Id == order.WarehouseId)
            ?? new Choice(order.WarehouseId, L("Unavailable warehouse"));
        foreach (var line in order.Lines)
            Cart.Add(new CartLine(line.ProductId, line.Sku, line.ProductName, line.Quantity, line.UnitPrice, line.Discount, line.TaxRate, order.Currency));
        CartChanged();
        LockCart(order.Id, customer, warehouse);
        _savedCartVersion = _cartVersion;
        await Load();
    }

    private async Task ReceiveOrder()
    {
        var order = await _queries.Order(Require<TradeOrder>().Id, OrderKind.Purchase);
        var lines = order.Lines.Where(x => x.Posted < x.Quantity).ToArray();
        if (lines.Length == 0)
            throw new BusinessRuleException("This order has no units pending receipt.");
        var f = Form("Receive", "Enter the received quantity for each line. Leave zero for lines with no receipt.",
            lines.Select(x => FormField.Entry($"{x.ProductName} · {x.Quantity - x.Posted:0.####} pending", 0)).ToArray());
        if (f is null)
            return;
        var quantities = lines.Select((x, index) => new QuantityInput(x.Id, f[index].Decimal())).Where(x => x.Quantity != 0).ToArray();
        await Execute("Purchase.Receive", new { order.Id, quantities }, key => _trade.Receive(key, order.Id, quantities));
    }

    private async Task ReturnOrder(OrderKind kind)
    {
        var order = await _queries.Order(Require<TradeOrder>().Id, kind);
        var offset = 0;
        var sources = await _queries.ReturnSources(order.Id, kind, offset);
        while (sources.HasMore && Confirm("Load the next page of eligible receipts?"))
        {
            offset += 50;
            sources = await _queries.ReturnSources(order.Id, kind, offset);
        }
        var choices = sources.Items.Select(x => new Choice(x.Id, $"{x.CreatedAtUtc.ToLocalTime():g} · {x.Amount:N2} {order.Currency} · {x.Id:N}")).ToArray();
        if (choices.Length == 0)
            throw new BusinessRuleException("The selected order has no returnable items.");
        var f = Form("Return", "", FormField.Pick("Original posting", choices, choices[0]), FormField.Entry("Reason"),
            FormField.Pick("Sellable", new[] { true, false }, true));
        if (f is null)
            return;
        var original = f[0].Value<Choice>().Id;
        var reason = f[1].Text;
        var sellable = kind == OrderKind.Purchase || f[2].Value<bool>();
        var eligible = await _queries.ReturnItems(original, kind);
        if (eligible.Length == 0)
            throw new BusinessRuleException("The selected document has no returnable units.");
        var quantitiesForm = Form("Return quantities", "", eligible.Select(x =>
            FormField.Entry($"{x.Product} · {x.Remaining:0.####} eligible", 0)).ToArray());
        if (quantitiesForm is null)
            return;
        var quantities = eligible.Select((x, index) => new QuantityInput(x.LineId, quantitiesForm[index].Decimal()))
            .Where(x => x.Quantity != 0).ToArray();
        await Execute("Return", new { order.Id, kind, original, quantities, sellable, reason },
            key => _trade.Return(key, order.Id, kind, original, quantities, sellable, reason));
    }
}
