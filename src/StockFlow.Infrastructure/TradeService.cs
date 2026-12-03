using Microsoft.EntityFrameworkCore;
using StockFlow.Application;
using StockFlow.Domain;

namespace StockFlow.Infrastructure;

public sealed class TradeService(SqlWork work, StockEngine stock)
{
    public Task<Guid> Create(Guid key, NewOrder input, CancellationToken ct = default) => work.Command(
        input.Kind == OrderKind.Sale ? Permission.Sell : Permission.Purchase, key, "Order.Create", input,
        async (db, actor) =>
        {
            if (!Enum.IsDefined(input.Kind) || input.Items.Count is 0 or > 100)
                throw new BusinessRuleException("Add between one and 100 order lines.");
            await StockEngine.ActiveWarehouse(db, input.WarehouseId, ct);
            var partnerType = input.Kind == OrderKind.Sale ? PartnerType.Customer : PartnerType.Supplier;
            if (!await db.Partners.AnyAsync(x => x.Id == input.PartnerId && x.Type == partnerType && x.IsActive, ct))
                throw new BusinessRuleException("Select an active customer or supplier.");

            var lines = new List<(Product Product, OrderItemInput Item)>();
            await StockEngine.LoadProducts(db, input.Items.Select(x => x.ProductId).Distinct().ToArray(), ct);
            foreach (var item in input.Items)
            {
                var product = await StockEngine.ValidateUnit(db, item.ProductId, item.Quantity, ct);
                if (!product.IsActive)
                    throw new BusinessRuleException("Archived products cannot be added to an order.");
                var catalogPrice = input.Kind == OrderKind.Sale ? product.SellingPrice : product.PurchasePrice;
                if (item.ExpectedUnitPrice is decimal expectedPrice && catalogPrice != expectedPrice ||
                    item.ExpectedTaxRate is decimal expectedTax && product.TaxRate != expectedTax ||
                    item.ExpectedCurrency is not null && product.Currency != item.ExpectedCurrency)
                    throw new BusinessRuleException("Catalog price, tax or currency changed. Refresh the cart before checkout.");
                if (input.Kind == OrderKind.Sale && (item.Discount > 0 ||
                    item.UnitPrice is decimal price && price != product.SellingPrice))
                    Authorization.Demand(await SqlWork.Permissions(db, actor.Role, ct), Permission.Discount);
                lines.Add((product, item));
            }
            var currency = lines[0].Product.Currency;
            if (lines.Any(x => x.Product.Currency != currency))
                throw new BusinessRuleException("An order must have a single currency.");
            var id = Guid.NewGuid();
            var order = new TradeOrder
            {
                Id = id,
                Number = $"{(input.Kind == OrderKind.Sale ? "SO" : "PO")}-{work.Now:yyyyMMdd}-{id:N}",
                Kind = input.Kind,
                Status = OrderStatus.Draft,
                PartnerId = input.PartnerId,
                WarehouseId = input.WarehouseId,
                Currency = currency,
                ActorId = actor.Id,
                CreatedAtUtc = work.Now
            };
            foreach (var (product, item) in lines)
            {
                var price = item.UnitPrice ?? (input.Kind == OrderKind.Sale ? product.SellingPrice : product.PurchasePrice);
                var totals = Rules.LineTotals(item.Quantity, price, item.Discount, product.TaxRate);
                order.Lines.Add(new TradeLine
                {
                    OrderId = id,
                    ProductId = product.Id,
                    ProductName = product.Name,
                    Sku = product.Sku,
                    Quantity = item.Quantity,
                    UnitPrice = price,
                    Discount = item.Discount,
                    TaxRate = product.TaxRate,
                    Net = totals.Net,
                    Tax = totals.Tax,
                    Total = totals.Total
                });
            }
            db.Orders.Add(order);
            return id;
        }, ct);

    public Task<Guid> ChangeDraft(Guid key, Guid orderId, OrderKind kind, bool cancel, CancellationToken ct = default) =>
        work.Command(kind == OrderKind.Sale ? Permission.Sell : Permission.Purchase, key,
            cancel ? "Order.Cancel" : "Order.Submit", new { orderId, kind, cancel }, async (db, actor) =>
        {
            var order = await Load(db, orderId, kind, actor, ct);
            if (order.Status != OrderStatus.Draft && !(cancel && order.Status is OrderStatus.Ordered or OrderStatus.Confirmed))
                throw new BusinessRuleException("This order cannot change status.");
            SetOrderStatus(db, order, actor, cancel ? OrderStatus.Cancelled : kind == OrderKind.Sale ? OrderStatus.Confirmed : OrderStatus.Ordered, key);
            if (kind == OrderKind.Purchase)
                await stock.Notify(db, "PurchaseReceipt", order.Id, !cancel, $"Awaiting receipt for {order.Number}.", ct);
            return orderId;
        }, ct);

    public Task<Guid> CompleteSale(Guid key, Guid orderId, IReadOnlyList<PaymentInput> payments, CancellationToken ct = default) =>
        work.Command(Permission.Sell, key, "Sale.Complete", new { orderId, payments }, async (db, actor) =>
        {
            var order = await Load(db, orderId, OrderKind.Sale, actor, ct);
            if (order.Status is not (OrderStatus.Draft or OrderStatus.Ordered or OrderStatus.Confirmed))
                throw new BusinessRuleException("This sale was already posted or cancelled.");
            if (payments.Count > 10)
                throw new BusinessRuleException("Use at most ten payment records.");
            foreach (var payment in payments)
                ValidatePayment(payment);
            var total = order.Lines.Sum(x => x.Total);
            var paid = payments.Sum(x => x.Amount);
            if (paid > total)
                throw new BusinessRuleException("Payments exceed the sale total.");
            var customer = await db.Partners.SingleAsync(x => x.Id == order.PartnerId, ct);
            if (!customer.IsActive)
                throw new BusinessRuleException("Choose a sale with an active customer.");
            if (total > paid && customer.CreditLimit > 0)
            {
                var exposure = await db.Ledger.Where(x => x.PartnerId == customer.Id && x.Currency == customer.CreditCurrency)
                    .GroupBy(x => x.OrderId).Select(g => g.Sum(x => x.Amount)).Where(amount => amount > 0).SumAsync(ct);
                var independent = await db.AccountDocuments.Where(x => x.PartnerId == customer.Id && x.Currency == customer.CreditCurrency)
                    .SumAsync(x => x.Amount, ct);
                if (order.Currency != customer.CreditCurrency || exposure + Math.Max(independent, 0) + total - paid > customer.CreditLimit)
                    throw new BusinessRuleException("The customer credit limit would be exceeded.");
            }
            order.PaymentDueUtc = work.Now.AddDays(customer.PaymentTermsDays);
            await StockEngine.ActiveWarehouse(db, order.WarehouseId, ct);
            var id = Guid.NewGuid();
            var lines = new List<PostingLine>();
            var batch = await StockEngine.LoadMoves(db, order.WarehouseId, order.Lines.Select(x => x.ProductId).Distinct().ToArray(), ct);
            foreach (var line in order.Lines.OrderBy(x => x.ProductId))
            {
                await StockEngine.ValidateUnit(db, line.ProductId, line.Quantity, ct);
                line.UnitCost = await stock.Move(db, line.ProductId, order.WarehouseId, -line.Quantity, null,
                    MovementType.Sale, id, actor.Id, "", ct, batch);
                line.Posted = line.Quantity;
                lines.Add(new PostingLine
                {
                    PostingId = id,
                    OrderId = order.Id,
                    OrderLineId = line.Id,
                    Quantity = line.Quantity,
                    UnitCost = line.UnitCost,
                    Net = line.Net,
                    Tax = line.Tax
                });
            }
            AddPosting(db, order, actor, id, PostingKind.Sale, total, lines);
            foreach (var payment in payments)
                AddPosting(db, order, actor, Guid.NewGuid(), PostingKind.Payment, -payment.Amount, [], payment.Method);
            SetOrderStatus(db, order, actor, OrderStatus.Completed, key);
            return id;
        }, ct);

    public Task<Guid> Receive(Guid key, Guid orderId, IReadOnlyList<QuantityInput> quantities, CancellationToken ct = default) =>
        work.Command(Permission.Purchase, key, "Purchase.Receive", new { orderId, quantities }, async (db, actor) =>
        {
            var order = await Load(db, orderId, OrderKind.Purchase, actor, ct);
            if (order.Status is not (OrderStatus.Ordered or OrderStatus.PartiallyReceived))
                throw new BusinessRuleException("Order the purchase before receiving stock.");
            ValidateQuantities(quantities);
            await StockEngine.ActiveWarehouse(db, order.WarehouseId, ct);
            var previous = await db.PostingLines.Where(x => db.Postings.Any(p =>
                p.Id == x.PostingId && p.OrderId == orderId && p.Kind == PostingKind.Receipt))
                .GroupBy(x => x.OrderLineId).Select(g => new { Id = g.Key, Net = g.Sum(x => x.Net), Tax = g.Sum(x => x.Tax) })
                .ToDictionaryAsync(x => x.Id, ct);
            var id = Guid.NewGuid();
            var lines = new List<PostingLine>();
            foreach (var item in quantities)
            {
                var line = order.Lines.SingleOrDefault(x => x.Id == item.Id)
                    ?? throw new BusinessRuleException("The order does not contain that line.");
                if (line.Posted + item.Quantity > line.Quantity)
                    throw new BusinessRuleException("Received quantity would exceed the order.");
                await StockEngine.ValidateUnit(db, line.ProductId, item.Quantity, ct);
                var posted = previous.GetValueOrDefault(line.Id);
                line.Posted += item.Quantity;
                var net = Rules.Allocate(line.Net, line.Quantity, posted?.Net ?? 0, line.Posted);
                var tax = Rules.Allocate(line.Tax, line.Quantity, posted?.Tax ?? 0, line.Posted);
                var cost = Rules.RoundCost(line.Net / line.Quantity);
                await stock.Move(db, line.ProductId, order.WarehouseId, item.Quantity, cost,
                    MovementType.Purchase, id, actor.Id, "", ct);
                lines.Add(new PostingLine
                {
                    PostingId = id,
                    OrderId = order.Id,
                    OrderLineId = line.Id,
                    Quantity = item.Quantity,
                    UnitCost = cost,
                    Net = net,
                    Tax = tax
                });
            }
            AddPosting(db, order, actor, id, PostingKind.Receipt, lines.Sum(x => x.Net + x.Tax), lines);
            var complete = order.Lines.All(x => x.Posted == x.Quantity);
            SetOrderStatus(db, order, actor, complete
                ? order.Lines.Any(x => x.Returned > 0) ? OrderStatus.PartiallyReturned : OrderStatus.Completed
                : OrderStatus.PartiallyReceived, key);
            var supplierTerms = await db.Partners.Where(x => x.Id == order.PartnerId).Select(x => x.PaymentTermsDays).SingleAsync(ct);
            order.PaymentDueUtc ??= work.Now.AddDays(supplierTerms);
            await stock.Notify(db, "PurchaseReceipt", order.Id, !complete, $"Awaiting receipt for {order.Number}.", ct);
            return id;
        }, ct);

    public Task<Guid> Return(Guid key, Guid orderId, OrderKind kind, Guid originalPostingId,
        IReadOnlyList<QuantityInput> quantities, bool sellable, string reason, CancellationToken ct = default) =>
        work.Command(kind == OrderKind.Sale ? Permission.SalesReturn : Permission.Purchase, key, "Order.Return",
            new { orderId, kind, originalPostingId, quantities, sellable, reason }, async (db, actor) =>
        {
            var order = await Load(db, orderId, kind, actor, ct, returnScope: true);
            ValidateQuantities(quantities);
            reason = CatalogService.Required(reason, 500);
            await StockEngine.ActiveWarehouse(db, order.WarehouseId, ct);
            var original = await db.Postings.AsNoTracking().Include(x => x.Lines).SingleOrDefaultAsync(x =>
                x.Id == originalPostingId && x.OrderId == orderId &&
                x.Kind == (kind == OrderKind.Sale ? PostingKind.Sale : PostingKind.Receipt), ct)
                ?? throw new BusinessRuleException("Select an original sale or purchase receipt.");
            var ids = original.Lines.Select(x => x.Id).ToArray();
            var old = await db.PostingLines.AsNoTracking().Where(x => x.OriginalLineId.HasValue && ids.Contains(x.OriginalLineId.Value))
                .GroupBy(x => x.OriginalLineId!.Value)
                .Select(g => new { Id = g.Key, Quantity = g.Sum(x => x.Quantity), Net = g.Sum(x => x.Net), Tax = g.Sum(x => x.Tax) })
                .ToDictionaryAsync(x => x.Id, ct);
            var id = Guid.NewGuid();
            var lines = new List<PostingLine>();
            foreach (var item in quantities)
            {
                var source = original.Lines.SingleOrDefault(x => x.Id == item.Id)
                    ?? throw new BusinessRuleException("The original document does not contain that line.");
                var line = order.Lines.Single(x => x.Id == source.OrderLineId);
                var prior = old.GetValueOrDefault(source.Id);
                var returned = (prior?.Quantity ?? 0) + item.Quantity;
                if (returned > source.Quantity)
                    throw new BusinessRuleException("The return exceeds the eligible quantity.");
                await StockEngine.ValidateUnit(db, line.ProductId, item.Quantity, ct);
                if (kind == OrderKind.Purchase || sellable)
                    await stock.Move(db, line.ProductId, order.WarehouseId,
                        kind == OrderKind.Purchase ? -item.Quantity : item.Quantity, source.UnitCost,
                        kind == OrderKind.Purchase ? MovementType.PurchaseReturn : MovementType.SalesReturn,
                        id, actor.Id, reason, ct);
                line.Returned += item.Quantity;
                lines.Add(new PostingLine
                {
                    PostingId = id,
                    OrderId = order.Id,
                    OrderLineId = line.Id,
                    OriginalLineId = source.Id,
                    Quantity = item.Quantity,
                    UnitCost = source.UnitCost,
                    Sellable = sellable,
                    Net = Rules.Allocate(source.Net, source.Quantity, prior?.Net ?? 0, returned),
                    Tax = Rules.Allocate(source.Tax, source.Quantity, prior?.Tax ?? 0, returned)
                });
            }
            AddPosting(db, order, actor, id, kind == OrderKind.Sale ? PostingKind.SaleReturn : PostingKind.PurchaseReturn,
                -lines.Sum(x => x.Net + x.Tax), lines, note: reason);
            if (kind == OrderKind.Sale || order.Status != OrderStatus.PartiallyReceived)
                SetOrderStatus(db, order, actor, order.Lines.All(x => x.Returned == x.Posted) ? OrderStatus.Returned : OrderStatus.PartiallyReturned, key);
            return id;
        }, ct);

    public Task<Guid> RecordPayment(Guid key, Guid orderId, PaymentInput payment, bool refund, CancellationToken ct = default) =>
        work.Command(Permission.Finance, key, refund ? "Payment.Refund" : "Payment.Record", new { orderId, payment, refund },
            async (db, actor) =>
        {
            ValidatePayment(payment);
            var order = await db.Orders.FindAsync([orderId], ct) ?? throw new BusinessRuleException("Order was not found.");
            var balance = await db.Ledger.Where(x => x.OrderId == orderId).SumAsync(x => x.Amount, ct);
            if (payment.Amount > (refund ? -balance : balance))
                throw new BusinessRuleException("Amount exceeds the outstanding balance or available credit.");
            AddPosting(db, order, actor, key, refund ? PostingKind.Refund : PostingKind.Payment,
                refund ? payment.Amount : -payment.Amount, [], payment.Method);
            return key;
        }, ct);

    public Task<Guid> ReversePayment(Guid key, Guid postingId, string reason, CancellationToken ct = default) =>
        work.Command(Permission.Finance, key, "Payment.Reverse", new { postingId, reason }, async (db, actor) =>
        {
            var note = CatalogService.Required(reason, 500);
            var original = await db.Postings.AsNoTracking().SingleOrDefaultAsync(p =>
                p.Id == postingId && (p.Kind == PostingKind.Payment || p.Kind == PostingKind.Refund), ct)
                ?? throw new BusinessRuleException("Select a posted payment or refund.");
            if (await db.Postings.AnyAsync(p => p.ReversesPostingId == postingId, ct))
                throw new BusinessRuleException("This payment or refund has already been reversed.");
            var entry = await db.Ledger.AsNoTracking().SingleAsync(x => x.PostingId == postingId, ct);
            var order = await db.Orders.SingleAsync(x => x.Id == original.OrderId, ct);
            AddPosting(db, order, actor, key, PostingKind.PaymentReversal, -entry.Amount, [], original.Method, note, original.Id);
            work.Audit(db, actor.Id, "Payment.Correction", "Posting", original.Id, key, newValues: note);
            return key;
        }, ct);

    private void SetOrderStatus(StockFlowDb db, TradeOrder order, User actor, OrderStatus status, Guid key)
    {
        if (status == order.Status)
            return;
        work.Audit(db, actor.Id, "Order.Status", "Order", order.Id, key, order.Status.ToString(), status.ToString());
        order.Status = status;
    }

    private void AddPosting(StockFlowDb db, TradeOrder order, User actor, Guid id, PostingKind kind, decimal amount,
        List<PostingLine> lines, PaymentMethod? method = null, string note = "", Guid? reverses = null)
    {
        db.Postings.Add(new Posting
        {
            Id = id,
            OrderId = order.Id,
            Kind = kind,
            ActorId = actor.Id,
            Amount = Math.Abs(amount),
            Method = method,
            ReversesPostingId = reverses,
            Note = note,
            CreatedAtUtc = work.Now,
            Lines = lines
        });
        db.Ledger.Add(new AccountEntry
        {
            PartnerId = order.PartnerId,
            OrderId = order.Id,
            PostingId = id,
            Currency = order.Currency,
            Amount = amount,
            CreatedAtUtc = work.Now
        });
    }

    private static async Task<TradeOrder> Load(StockFlowDb db, Guid id, OrderKind kind, User actor, CancellationToken ct, bool returnScope = false)
    {
        var includeAll = kind == OrderKind.Purchase ||
            (await SqlWork.Permissions(db, actor.Role, ct)).Contains(Permission.SalesHistory) || returnScope;
        return await db.Orders.Include(x => x.Lines).SingleOrDefaultAsync(x =>
            x.Id == id && x.Kind == kind && (includeAll || x.ActorId == actor.Id), ct)
            ?? throw new BusinessRuleException("Order was not found or is unavailable to your account.");
    }

    private static void ValidateQuantities(IReadOnlyList<QuantityInput> items)
    {
        if (items.Count is 0 or > 100 || items.Select(x => x.Id).Distinct().Count() != items.Count)
            throw new BusinessRuleException("Select unique lines and enter the quantities.");
        foreach (var item in items)
            Rules.Quantity(item.Quantity);
    }

    private static void ValidatePayment(PaymentInput payment)
    {
        if (!Enum.IsDefined(payment.Method) || payment.Amount <= 0 || payment.Amount > 1_000_000_000_000_000_000m
            || Rules.Money(payment.Amount) != payment.Amount)
            throw new BusinessRuleException("Enter a positive payment amount with two decimal places.");
    }
}
