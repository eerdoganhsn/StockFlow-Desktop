using Microsoft.EntityFrameworkCore;
using StockFlow.Application;
using StockFlow.Domain;

namespace StockFlow.Infrastructure;

public sealed partial class CatalogService
{
    public Task<IReadOnlyList<Choice>> PosCustomerChoices(Guid? selectedId = null, CancellationToken ct = default) =>
        work.Read<IReadOnlyList<Choice>>(Permission.Sell, async (db, _) =>
        {
            var customers = db.Partners.AsNoTracking().Where(x => x.IsActive && x.Type == PartnerType.Customer)
                .Select(x => new { x.Id, x.Name });
            var choices = customers.OrderBy(x => x.Name).ThenBy(x => x.Id).Take(100);
            if (selectedId is Guid id)
                choices = choices.Union(customers.Where(x => x.Id == id));

            return await choices.OrderBy(x => x.Name).ThenBy(x => x.Id)
                .Select(x => new Choice(x.Id, x.Name)).ToArrayAsync(ct);
        }, ct);

    public Task<Choice?> PosCustomer(Guid id, CancellationToken ct = default) =>
        work.Read(Permission.Sell, (db, _) => db.Partners.AsNoTracking()
            .Where(x => x.Id == id && x.IsActive && x.Type == PartnerType.Customer)
            .Select(x => new Choice(x.Id, x.Name)).SingleOrDefaultAsync(ct), ct);

    public Task<Choice[]> FindPosCustomers(string search, CancellationToken ct = default) =>
        work.Read(Permission.Sell, async (db, _) =>
        {
            var term = search.Trim();
            if (term.Length is 0 or > 160)
                throw new BusinessRuleException("Enter a customer name or code of 1 to 160 characters.");
            return await db.Partners.AsNoTracking()
                .Where(x => x.IsActive && x.Type == PartnerType.Customer &&
                    (x.Code.StartsWith(term) || x.Name.Contains(term)))
                .OrderByDescending(x => x.Code == term).ThenBy(x => x.Name).ThenBy(x => x.Id).Take(100)
                .Select(x => new Choice(x.Id, x.Name + " · " + x.Code)).ToArrayAsync(ct);
        }, ct);

    public Task<IReadOnlyList<Choice>> Choices(string type, CancellationToken ct = default, bool includeArchived = false)
    {
        var permission = type switch
        {
            "Customers" => Permission.Sell,
            "Suppliers" => Permission.Purchase,
            "Warehouse managers" => Permission.Users,
            _ => Permission.View
        };
        return work.Read<IReadOnlyList<Choice>>(permission, async (db, _) =>
        {
            var query = type switch
            {
                "Products" => db.Products.Where(x => x.IsActive).Select(x => new { x.Id, Name = x.Sku + " · " + x.Name }),
                "Categories" => db.Categories.Where(x => includeArchived || x.IsActive).Select(x => new { x.Id, x.Name }),
                "Brands" => db.Brands.Where(x => includeArchived || x.IsActive).Select(x => new { x.Id, x.Name }),
                "Units" => db.Units.Where(x => includeArchived || x.IsActive).Select(x => new { x.Id, x.Name }),
                "Warehouses" => db.Warehouses.Where(x => x.IsActive).Select(x => new { x.Id, x.Name }),
                "Customers" => db.Partners.Where(x => x.IsActive && x.Type == PartnerType.Customer).Select(x => new { x.Id, x.Name }),
                "Warehouse managers" => db.Users.Where(x => x.Active).Select(x => new { x.Id, x.Name }),
                "Suppliers" => db.Partners.Where(x => x.IsActive && x.Type == PartnerType.Supplier).Select(x => new { x.Id, x.Name }),
                _ => throw new BusinessRuleException("Unknown lookup.")
            };
            var items = await query.OrderBy(x => x.Name).ThenBy(x => x.Id).Take(2000).ToListAsync(ct);
            return items.Select(x => new Choice(x.Id, x.Name)).ToArray();
        }, ct);
    }
}
