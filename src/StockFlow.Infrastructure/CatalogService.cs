using FluentValidation;
using Microsoft.EntityFrameworkCore;
using StockFlow.Application;
using StockFlow.Domain;

namespace StockFlow.Infrastructure;

public sealed partial class CatalogService(SqlWork work)
{
    public Task<Page<Product>> Products(string search, int offset = 0, bool includeArchived = false,
        Guid? category = null, CancellationToken ct = default, ProductFilter? filter = null) => work.Read(Permission.View, async (db, _) =>
    {
        search = search.Trim();
        var criteria = filter ?? new ProductFilter();
        category ??= criteria.Category;
        var query = db.Products.AsNoTracking().Where(x => (includeArchived || x.IsActive) &&
            (!category.HasValue || x.CategoryId == category) && (!criteria.Brand.HasValue || x.BrandId == criteria.Brand) &&
            (!criteria.Unit.HasValue || x.UnitId == criteria.Unit) && (!criteria.Active.HasValue || x.IsActive == criteria.Active) &&
            (search == "" || x.Name.Contains(search) || x.Sku.Contains(search) || x.Barcode == search || x.Code == search));
        var sorted = criteria.Sort switch
        {
            ProductSort.Sku => criteria.Descending ? query.OrderByDescending(x => x.Sku) : query.OrderBy(x => x.Sku),
            ProductSort.SellingPrice => criteria.Descending ? query.OrderByDescending(x => x.SellingPrice) : query.OrderBy(x => x.SellingPrice),
            ProductSort.Updated => criteria.Descending ? query.OrderByDescending(x => x.UpdatedAtUtc) : query.OrderBy(x => x.UpdatedAtUtc),
            _ => criteria.Descending ? query.OrderByDescending(x => x.Name) : query.OrderBy(x => x.Name)
        };
        return await ToPage(sorted.ThenBy(x => x.Id), offset, ct);
    }, ct);

    public Task<Product?> FindScannedProduct(string value, CancellationToken ct = default) =>
        work.Read(Permission.Sell, (db, _) => db.Products.AsNoTracking()
            .Where(product => product.IsActive && (product.Barcode == value || product.Sku == value))
            .OrderByDescending(product => product.Barcode == value).ThenBy(product => product.Id)
            .FirstOrDefaultAsync(ct), ct);

    public Task<Guid> SaveProduct(ProductInput input, CancellationToken ct = default) =>
        work.Atomic(async db =>
        {
            var actor = await work.Actor(db, Permission.Catalog, ct);
            var product = await ApplyProduct(db, input, actor.Id, ct);
            return product.Id;
        }, ct);

    internal async Task<Product> ApplyProduct(StockFlowDb db, ProductInput input, Guid actor, CancellationToken ct)
    {
        input = input with
        {
            Code = input.Code.Trim().ToUpperInvariant(),
            Sku = input.Sku.Trim().ToUpperInvariant(),
            Name = input.Name.Trim(),
            Currency = input.Currency.Trim().ToUpperInvariant(),
            Barcode = string.IsNullOrWhiteSpace(input.Barcode) ? null : input.Barcode.Trim()
        };
        await new ProductValidator().ValidateAndThrowAsync(input, ct);
        Rules.Price(input.PurchasePrice);
        Rules.Price(input.SellingPrice);
        await CheckLookup(db.Categories, input.CategoryId, "Category", ct);
        await CheckLookup(db.Brands, input.BrandId, "Brand", ct);
        await CheckLookup(db.Units, input.UnitId, "Unit", ct);
        var product = input.Id is null ? new Product { CreatedAtUtc = work.Now }
            : await db.Products.FindAsync([input.Id.Value], ct) ?? throw new BusinessRuleException("Product was not found.");
        if (input.Id.HasValue && (product.Currency != input.Currency || product.UnitId != input.UnitId) &&
            (await db.StockMovements.AnyAsync(x => x.ProductId == product.Id, ct) ||
             await db.OrderLines.AnyAsync(x => x.ProductId == product.Id, ct) ||
             await db.TransferLines.AnyAsync(x => x.ProductId == product.Id, ct) ||
             await db.CountLines.AnyAsync(x => x.ProductId == product.Id, ct)))
            throw new BusinessRuleException("Unit and currency cannot change after a product has transaction history.");
        var old = input.Id.HasValue ? $"SKU={product.Sku}, Price={product.SellingPrice}, Active={product.IsActive}" : "";
        product.Code = input.Code;
        product.Sku = input.Sku;
        product.Barcode = input.Barcode;
        product.Name = input.Name;
        product.Description = input.Description;
        product.CategoryId = input.CategoryId;
        product.BrandId = input.BrandId;
        product.UnitId = input.UnitId;
        product.PurchasePrice = input.PurchasePrice;
        product.SellingPrice = input.SellingPrice;
        product.TaxRate = input.TaxRate;
        product.MinimumStock = input.MinimumStock;
        product.MaximumStock = input.MaximumStock;
        product.ReorderLevel = input.ReorderLevel;
        product.Currency = input.Currency;
        product.IsActive = input.Active;
        product.UpdatedAtUtc = work.Now;
        if (input.Id is null)
            db.Products.Add(product);
        work.Audit(db, actor, "Product.Save", "Product", product.Id, oldValues: old,
            newValues: $"SKU={product.Sku}, Price={product.SellingPrice}, Active={product.IsActive}");
        return product;
    }

    public Task<Guid> SaveCategory(Category input, CancellationToken ct = default) =>
        work.Atomic(async db =>
        {
            var actor = await work.Actor(db, Permission.Catalog, ct);
            var stored = await db.Categories.FindAsync([input.Id], ct);
            var categories = await db.Categories.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.ParentId, ct);
            var seen = new HashSet<Guid> { input.Id };
            for (var parent = input.ParentId; parent.HasValue;)
            {
                if (!seen.Add(parent.Value) || !categories.TryGetValue(parent.Value, out parent))
                    throw new BusinessRuleException("Choose an existing parent outside this category's descendants.");
            }
            var category = stored ?? new Category { Id = input.Id };
            category.Code = Required(input.Code, 64);
            category.Name = Required(input.Name, 160);
            category.Description = Text(input.Description);
            category.ParentId = input.ParentId;
            category.IsActive = input.IsActive;
            if (stored is null)
                db.Categories.Add(category);
            work.Audit(db, actor.Id, "Category.Save", "Category", category.Id);
            return category.Id;
        }, ct);

    public Task<Guid> SaveBrand(Brand input, CancellationToken ct = default) =>
        SaveLookup(db => db.Brands, input.Id, Permission.Catalog, x =>
        {
            x.Name = Required(input.Name, 160);
            x.Description = Text(input.Description);
            x.IsActive = input.IsActive;
        }, ct);

    public Task<Guid> SaveUnit(Unit input, CancellationToken ct = default) =>
        SaveLookup(db => db.Units, input.Id, Permission.Catalog, x =>
        {
            x.Name = Required(input.Name, 64);
            x.Precision = input.Precision;
            x.BaseUnitId = input.BaseUnitId;
            x.FactorToBase = input.FactorToBase;
            x.IsActive = input.IsActive;
        }, ct, async (db, existing, _) =>
        {
            if (input.Precision is < 0 or > 4 || input.FactorToBase <= 0 || input.BaseUnitId is null && input.FactorToBase != 1)
                throw new BusinessRuleException("Choose a valid precision and a positive conversion factor.");
            Rules.Price(input.FactorToBase);
            if (input.BaseUnitId is Guid root &&
                (root == input.Id || !await db.Units.AnyAsync(x => x.Id == root && x.IsActive && x.BaseUnitId == null, ct)
                || await db.Units.AnyAsync(x => x.BaseUnitId == input.Id, ct)))
                throw new BusinessRuleException("Choose an active base unit without creating a conversion chain.");
            if (!input.IsActive && await db.Units.AnyAsync(x => x.BaseUnitId == input.Id && x.IsActive, ct))
                throw new BusinessRuleException("Archive units that depend on this base unit first.");
            if ((input.Precision < existing.Precision || input.BaseUnitId != existing.BaseUnitId || input.FactorToBase != existing.FactorToBase)
                && await db.Products.AnyAsync(x => x.UnitId == input.Id, ct))
                throw new BusinessRuleException("Create a new unit to change a conversion already assigned to a product.");
        });

    public Task<Guid> SaveWarehouse(Warehouse input, CancellationToken ct = default) =>
        SaveLookup(db => db.Warehouses, input.Id, Permission.Warehouse, x =>
        {
            x.Name = Required(input.Name, 160);
            x.Code = Required(input.Code, 64);
            x.Address = Text(input.Address);
            x.Description = Text(input.Description);
            x.ManagerId = input.ManagerId;
            x.IsActive = input.IsActive;
        }, ct, async (db, entity, actor) =>
        {
            if (input.ManagerId != entity.ManagerId)
            {
                Authorization.Demand(await SqlWork.Permissions(db, actor.Role, ct), Permission.Users);
                if (input.ManagerId is Guid manager && !await db.Users.AnyAsync(x => x.Id == manager && x.Active, ct))
                    throw new BusinessRuleException("Select an active warehouse manager.");
            }
            if (!input.IsActive && (await db.Inventory.AnyAsync(x => x.WarehouseId == entity.Id && x.QuantityOnHand != 0, ct) ||
                await db.Transfers.AnyAsync(x => (x.SourceId == entity.Id || x.DestinationId == entity.Id) &&
                    (x.Status == TransferStatus.Approved || x.Status == TransferStatus.InTransit), ct) ||
                await db.Orders.AnyAsync(x => x.WarehouseId == entity.Id &&
                    (x.Status == OrderStatus.Ordered || x.Status == OrderStatus.PartiallyReceived || x.Status == OrderStatus.Draft), ct) ||
                await db.Counts.AnyAsync(x => x.WarehouseId == entity.Id &&
                    (x.Status == CountStatus.InProgress || x.Status == CountStatus.AwaitingApproval), ct) ||
                await db.Settings.AnyAsync(x => x.DefaultWarehouseId == entity.Id, ct)))
                throw new BusinessRuleException("Clear stock, open orders, transfers, counts and the default warehouse setting before archiving.");
        });

    private Task<Guid> SaveLookup<T>(Func<StockFlowDb, DbSet<T>> set, Guid id, Permission permission,
        Action<T> apply, CancellationToken ct, Func<StockFlowDb, T, User, Task>? validate = null) where T : Record, new() =>
        work.Atomic(async db =>
        {
            var actor = await work.Actor(db, permission, ct);
            var stored = await set(db).FindAsync([id], ct);
            var entity = stored ?? new T { Id = id };
            if (validate is not null)
                await validate(db, entity, actor);
            apply(entity);
            if (stored is null)
                set(db).Add(entity);
            work.Audit(db, actor.Id, $"{typeof(T).Name}.Save", typeof(T).Name, id);
            return id;
        }, ct);

    public Task<Guid> SavePartner(Partner input, CancellationToken ct = default)
    {
        if (!Enum.IsDefined(input.Type))
            throw new BusinessRuleException("Invalid account type.");
        var permission = input.Type == PartnerType.Customer ? Permission.Sell : Permission.Purchase;
        return work.Atomic(async db =>
        {
            var actor = await work.Actor(db, permission, ct);
            var stored = await db.Partners.FindAsync([input.Id], ct);
            var row = stored ?? new Partner { Id = input.Id, Type = input.Type, CreatedAtUtc = work.Now };
            if (row.Type != input.Type)
                throw new BusinessRuleException("Account type cannot change.");
            NormalizePartner(row, input);
            if (stored is null)
                db.Partners.Add(row);
            work.Audit(db, actor.Id, "Partner.Save", "Partner", row.Id);
            return row.Id;
        }, ct);
    }

    internal static void NormalizePartner(Partner row, Partner input)
    {
        row.Code = Required(input.Code, 64);
        row.Name = Required(input.Name, 160);
        row.Contact = Text(input.Contact);
        row.TaxNumber = Text(input.TaxNumber, 64);
        row.Email = Text(input.Email, 254);
        if (row.Email.Length != 0 && (!System.Net.Mail.MailAddress.TryCreate(row.Email, out var address) || address.Address != row.Email))
            throw new BusinessRuleException("Enter a valid email address.");
        row.Phone = Text(input.Phone, 64);
        row.Address = Text(input.Address);
        row.Notes = Text(input.Notes);
        if (!Enum.IsDefined(input.CustomerType) || input.PaymentTermsDays is < 0 or > 365 || input.CreditLimit is < 0 or > 1_000_000_000
            || Rules.Money(input.CreditLimit) != input.CreditLimit || !System.Text.RegularExpressions.Regex.IsMatch(input.CreditCurrency, "^[A-Z]{3}$"))
            throw new BusinessRuleException("Enter valid account terms, currency and credit limit.");
        row.CustomerType = input.CustomerType;
        row.FirstName = Text(input.FirstName, 100);
        row.LastName = Text(input.LastName, 100);
        row.TaxOffice = Text(input.TaxOffice, 100);
        row.City = Text(input.City, 100);
        row.Country = Text(input.Country, 100);
        row.CreditLimit = input.CreditLimit;
        row.CreditCurrency = input.CreditCurrency;
        row.PaymentTermsDays = input.PaymentTermsDays;
        if (row.Type == PartnerType.Customer && row.CustomerType == CustomerType.Individual && (row.FirstName.Length == 0 || row.LastName.Length == 0))
            throw new BusinessRuleException("Enter a first and last name for an individual customer.");
        row.IsActive = input.IsActive;
    }

    private static async Task CheckLookup<T>(DbSet<T> records, Guid? id, string name, CancellationToken ct) where T : Record
    {
        if (id.HasValue && !await records.AnyAsync(x => x.Id == id, ct))
            throw new BusinessRuleException($"{name} was not found.");
    }

    internal static string Required(string value, int limit)
    {
        value = Text(value, limit);
        return value.Length == 0 ? throw new BusinessRuleException("Complete all required fields.") : value;
    }

    internal static string Text(string value, int limit = 500)
    {
        value = value.Trim();
        return value.Length > limit ? throw new BusinessRuleException($"Text exceeds {limit} characters.") : value;
    }

    internal static async Task<Page<T>> ToPage<T>(IQueryable<T> query, int offset, CancellationToken ct)
    {
        const int size = 50;
        offset = Math.Max(0, offset);
        var items = await query.Skip(offset).Take(size + 1).ToListAsync(ct);
        return new Page<T>(items.Take(size).ToArray(), offset, items.Count > size);
    }

}
