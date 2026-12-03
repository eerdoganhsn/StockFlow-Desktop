using System.Globalization;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using StockFlow.Application;
using StockFlow.Domain;
using StockFlow.Infrastructure;

namespace StockFlow.Desktop;

public sealed partial class ShellViewModel
{
    private async Task ProductPage(string search)
    {
        var page = await _catalog.Products(search, _offset, !IsPos, IsPos ? _posCategory : null, ReadToken, filter: IsPos ? null : _productFilter);
        if (IsPos)
        {
            var selectedWarehouse = _heldWarehouse ?? PosWarehouse;
            var selectedCustomer = _heldCustomer ?? PosCustomer;
            var warehouses = await _catalog.Choices("Warehouses", ReadToken);
            var customers = await _catalog.PosCustomerChoices(selectedCustomer?.Id, ReadToken);
            _refreshingPosChoices = true;
            try
            {
                PosWarehouses = IncludeHeldChoice(warehouses, _heldWarehouse);
                PosCustomers = IncludeHeldChoice(customers, _heldCustomer);
                PosWarehouse = PosWarehouses.FirstOrDefault(x => x.Id == selectedWarehouse?.Id) ??
                    PosWarehouses.FirstOrDefault(x => x.Id == _companySettings.DefaultWarehouseId) ?? PosWarehouses.FirstOrDefault();
                PosCustomer = PosCustomers.FirstOrDefault(x => x.Id == selectedCustomer?.Id) ?? PosCustomers.FirstOrDefault();
            }
            finally { _refreshingPosChoices = false; }
            var availability = new Dictionary<Guid, StockRow>();
            if (PosWarehouse is { } warehouse)
            {
                var stock = await _queries.StockForProducts(warehouse.Id, page.Items.Select(x => x.Id).ToArray(), ReadToken);
                availability = stock.ToDictionary(x => x.ProductId);
            }
            Show(page, ["SKU", "Product", "Barcode", "Price", "Available"], x =>
                [x.Sku, x.Name, x.Barcode, Localizer.Format($"{x.SellingPrice:N2} {x.Currency}"), availability.GetValueOrDefault(x.Id)?.Available ?? 0]);
            Actions = [Action("Category filter", SelectPosCategory), Action("Cancel sale", CancelCart)];
            return;
        }
        Show(page, ["SKU", "Product", "Barcode", "Purchase price", "Selling price", "Currency", "Active"],
            x => [x.Sku, x.Name, x.Barcode, x.PurchasePrice, x.SellingPrice, x.Currency, x.IsActive]);
        Actions = Has(Permission.Catalog)
            ? [Action("New", () => EditProduct(null)), Action("Filter records", ProductFilters), Action("Edit", () => EditProduct(Require<Product>())),
                Action("Duplicate", () => EditProduct(Require<Product>(), true)), Action("Details", ProductDetails, false),
                Action("Product picture", Picture), Action("Barcode", SaveBarcode, false), Action("Labels PDF", SaveLabels, false),
                Action("Template", async () => await SaveFile(await _documents.ProductTemplate(), ".xlsx"), false),
                Action("Import", ImportProducts), Action("Export", async () => await SaveFile(await _documents.Products()), false)]
            : [Action("Filter records", ProductFilters), Action("Details", ProductDetails, false), Action("Barcode", SaveBarcode, false), Action("Labels PDF", SaveLabels, false)];
    }

    private static IReadOnlyList<Choice> IncludeHeldChoice(IReadOnlyList<Choice> choices, Choice? held) =>
        held is not null && choices.All(choice => choice.Id != held.Id) ? [.. choices, held] : choices;

    private ProductFilter _productFilter = new();
    private Guid? _posCategory;

    private async Task ProductFilters()
    {
        var archived = new[] { L("All"), L("Active"), L("Archived") };
        var fields = Form("Filter records", "",
            Lookup("Categories", await Options("Categories", true), _productFilter.Category),
            Lookup("Brands", await Options("Brands", true), _productFilter.Brand),
            Lookup("Units", await Options("Units", true), _productFilter.Unit),
            FormField.Pick("Status", archived, archived[_productFilter.Active is null ? 0 : _productFilter.Active.Value ? 1 : 2]),
            Pick("Sort", _productFilter.Sort),
            FormField.Pick("Descending", new[] { true, false }, _productFilter.Descending));
        if (fields is null)
            return;
        var status = Array.IndexOf(archived, fields[3].Value<string>());
        _productFilter = new ProductFilter(Optional(fields[0]), Optional(fields[1]), Optional(fields[2]),
            status == 0 ? null : status == 1, fields[4].Value<ProductSort>(), fields[5].Value<bool>());
        _offset = 0;
    }
    private async Task SelectPosCategory()
    {
        var choices = new[] { new Choice(Guid.Empty, L("All categories")) }.Concat(await _catalog.Choices("Categories")).ToArray();
        var selection = Form("Category filter", "", FormField.Pick("Categories", choices,
            choices.FirstOrDefault(x => x.Id == _posCategory) ?? choices[0]));
        if (selection is not null)
        {
            var id = selection[0].Value<Choice>().Id;
            _posCategory = id == Guid.Empty ? null : id;
            _offset = 0;
        }
    }

    private async Task EditProduct(Product? p, bool duplicate = false)
    {
        var categories = await Options("Categories", true);
        var brands = await Options("Brands", true);
        var units = await Options("Units", true);
        var fields = Form(duplicate ? "Duplicate" : p is null ? "New product" : "Edit product", "",
            FormField.Entry("Code", duplicate ? "" : p?.Code), FormField.Entry("SKU", duplicate ? "" : p?.Sku),
            FormField.Entry("Barcode", duplicate ? "" : p?.Barcode), FormField.Entry("Name", p?.Name),
            FormField.Entry("Description", p?.Description),
            Lookup("Categories", categories, p?.CategoryId), Lookup("Brands", brands, p?.BrandId), Lookup("Units", units, p?.UnitId),
            FormField.Entry("Purchase price", p?.PurchasePrice ?? 0), FormField.Entry("Selling price", p?.SellingPrice ?? 0),
            FormField.Entry("Tax rate", p?.TaxRate ?? _companySettings.DefaultTaxRate), FormField.Entry("Minimum stock", p?.MinimumStock ?? 0),
            FormField.Entry("Maximum stock", p?.MaximumStock ?? 0), FormField.Entry("Reorder level", p?.ReorderLevel ?? 0),
            FormField.Entry("Currency", p?.Currency ?? _companySettings.Currency), Active(p?.IsActive ?? true));
        if (fields is null)
            return;
        await _catalog.SaveProduct(new ProductInput(duplicate ? null : p?.Id, fields[0].Text, fields[1].Text, fields[2].Text,
            fields[3].Text, fields[8].Decimal(), fields[9].Decimal(), fields[10].Decimal(), fields[11].Decimal(),
            fields[15].Value<bool>(), Optional(fields[5]), Optional(fields[6]), Optional(fields[7]), fields[4].Text,
            fields[12].Decimal(), fields[13].Decimal(), fields[14].Text.Trim().ToUpperInvariant()));
    }

    private async Task<Choice[]> Options(string type, bool includeArchived = false) =>
        [new Choice(Guid.Empty, L("None")), .. await _catalog.Choices(type, includeArchived: includeArchived)];
    private static FormField Lookup(string label, Choice[] options, Guid? selected) =>
        FormField.Pick(label, options, options.FirstOrDefault(x => x.Id == selected) ?? options[0]);
    private static Guid? Optional(FormField field) => field.Value<Choice>().Id is var id && id != Guid.Empty ? id : null;

    private async Task SaveBarcode()
    {
        var product = Require<Product>();
        var fields = Form("Barcode", "Save a printable barcode image.", FormField.Entry("Barcode", product.Barcode ?? product.Sku),
            FormField.Pick("Format", new[] { "Code 128", "EAN-13", "QR" }, "Code 128"));
        if (fields is null)
            return;
        var dialog = new SaveFileDialog { FileName = "StockFlow-Barcode", Filter = "PNG image|*.png" };
        if (dialog.ShowDialog(Owner) != true)
            return;
        var pixels = await Task.Run(() => Documents.Barcode(fields[0].Text, fields[1].Value<string>()));
        var bitmap = BitmapSource.Create(pixels.Width, pixels.Height, 96, 96, PixelFormats.Bgra32, null, pixels.Pixels, pixels.Width * 4);
        bitmap.Freeze();
        await Task.Run(() =>
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = File.Create(dialog.FileName);
            encoder.Save(stream);
        });
    }

    private async Task ImportProducts()
    {
        var file = new OpenFileDialog { Filter = "Product files|*.xlsx;*.csv" };
        if (file.ShowDialog(Owner) != true)
            return;
        var preview = await _documents.PreviewProducts(file.FileName);
        if (preview.Count == 0)
            throw new BusinessRuleException("The file has no product rows.");
        var errors = preview.Where(x => x.Error != "").ToArray();
        if (errors.Length > 0)
        {
            var fields = errors.Take(50).Select(x => FormField.Entry($"Row {x.Row}", x.Error, true)).ToArray();
            ReadOnly("Import validation", $"{errors.Length} rows need correction. The first 50 errors are shown.", fields);
            if (Confirm("Export the full validation report?"))
                await SaveFile(new ExportTable("Import validation", ["Row", "Error"], errors.Select(x => new object?[] { x.Row, x.Error }).ToArray()));
            return;
        }

        var records = preview.Take(20).Select(x => FormField.Entry($"Row {x.Row}", $"{x.Product!.Sku} · {x.Product.Name}", true)).ToArray();
        if (Form("Confirm product import", $"{preview.Count} products will be added in a single transaction.", records) is not null)
            await _documents.ImportProducts(preview);
    }

    private async Task RecordsPage(string search)
    {
        switch (_page)
        {
            case "Categories":
                Show(await _queries.Records<Category>(Permission.View, search, _offset),
                    ["Code", "Name", "Description", "Active"], x => [x.Code, x.Name, x.Description, x.IsActive]);
                Actions = Has(Permission.Catalog) ? [Action("New", () => EditCategory(null)), Action("Edit", () => EditCategory(Require<Category>()))] : [];
                break;
            case "Brands":
                Show(await _queries.Records<Brand>(Permission.View, search, _offset),
                    ["Name", "Description", "Active"], x => [x.Name, x.Description, x.IsActive]);
                Actions = Has(Permission.Catalog) ? [Action("New", () => EditBrand(null)), Action("Edit", () => EditBrand(Require<Brand>()))] : [];
                break;
            case "Units":
                Show(await _queries.Records<Unit>(Permission.View, search, _offset),
                    ["Name", "Precision", "Conversion factor", "Active"], x => [x.Name, x.Precision, x.FactorToBase, x.IsActive]);
                Actions = Has(Permission.Catalog) ? [Action("New", () => EditUnit(null)), Action("Edit", () => EditUnit(Require<Unit>())), Action("Convert quantity", ConvertUnits, false)] : [Action("Convert quantity", ConvertUnits, false)];
                break;
            case "Warehouses":
                Show(await _queries.Records<Warehouse>(Permission.View, search, _offset),
                    ["Code", "Name", "Address", "Active"], x => [x.Code, x.Name, x.Address, x.IsActive]);
                var warehouseActions = new List<ToolbarAction>
                {
                    Action("Stock overview", () => OpenPage("Stock overview", warehouseId: Require<Warehouse>().Id), false),
                    Action("Stock movements", () => OpenPage("Stock movements", warehouseId: Require<Warehouse>().Id), false),
                    Action("Low stock alerts", () => OpenPage("Low stock alerts", warehouseId: Require<Warehouse>().Id), false)
                };
                if (Has(Permission.Warehouse))
                {
                    warehouseActions.Insert(0, Action("New", () => EditWarehouse(null)));
                    warehouseActions.Insert(1, Action("Edit", () => EditWarehouse(Require<Warehouse>())));
                    warehouseActions.Add(Action("Transfers", () => OpenPage("Transfers", warehouseId: Require<Warehouse>().Id), false));
                }
                Actions = warehouseActions.ToArray();
                break;
            default:
                var customer = _page == "Customers";
                Show(await _queries.Records<Partner>(customer ? Permission.Sell : Permission.Purchase, search, _offset),
                    ["Code", "Name", "Email", "Phone", "Active"], x => [x.Code, x.Name, x.Email, x.Phone, x.IsActive]);
                var kind = customer ? ImportKind.Customers : ImportKind.Suppliers;
                Actions = [Action("New", () => EditPartner(null, customer)), Action("Edit", () => EditPartner(Require<Partner>(), customer)), Action("Details", PartnerDetails, false),
                    Action("Template", async () => await SaveFile(await _documents.BatchTemplate(kind), ".xlsx"), false),
                    Action("Import", () => ImportBatch(kind)),
                    Action("Export", async () => await SaveFile(await _documents.PartnerExport(customer ? PartnerType.Customer : PartnerType.Supplier)), false)];
                break;
        }
    }

    private async Task EditCategory(Category? row)
    {
        var choices = await Options("Categories");
        var f = Form("Categories", "", FormField.Entry("Code", row?.Code), FormField.Entry("Name", row?.Name),
            FormField.Entry("Description", row?.Description), Lookup("Parent", choices, row?.ParentId), Active(row?.IsActive ?? true));
        if (f is not null)
            await _catalog.SaveCategory(new Category
            {
                Id = row?.Id ?? Guid.NewGuid(),
                Code = f[0].Text,
                Name = f[1].Text,
                Description = f[2].Text,
                ParentId = Optional(f[3]),
                IsActive = f[4].Value<bool>()
            });
    }

    private async Task EditBrand(Brand? row)
    {
        var f = Form("Brands", "", FormField.Entry("Name", row?.Name),
            FormField.Entry("Description", row?.Description), Active(row?.IsActive ?? true));
        if (f is not null)
            await _catalog.SaveBrand(new Brand
            {
                Id = row?.Id ?? Guid.NewGuid(),
                Name = f[0].Text,
                Description = f[1].Text,
                IsActive = f[2].Value<bool>()
            });
    }

    private async Task EditUnit(Unit? row)
    {
        var units = (await Options("Units")).Where(x => x.Id != row?.Id).ToArray();
        var f = Form("Units", "Choose a base unit to define a conversion.",
            FormField.Entry("Name", row?.Name), FormField.Pick("Precision", Enumerable.Range(0, 5), row?.Precision ?? 0),
            Lookup("Base unit", units, row?.BaseUnitId), FormField.Entry("Conversion factor", row?.FactorToBase ?? 1),
            Active(row?.IsActive ?? true));
        if (f is not null)
            await _catalog.SaveUnit(new Unit
            {
                Id = row?.Id ?? Guid.NewGuid(),
                Name = f[0].Text,
                Precision = f[1].Value<int>(),
                BaseUnitId = Optional(f[2]),
                FactorToBase = f[3].Decimal(),
                IsActive = f[4].Value<bool>()
            });
    }

    private async Task EditWarehouse(Warehouse? row)
    {
        var fields = new List<FormField> { FormField.Entry("Code", row?.Code), FormField.Entry("Name", row?.Name),
            FormField.Entry("Address", row?.Address), FormField.Entry("Description", row?.Description), Active(row?.IsActive ?? true) };
        if (Has(Permission.Users))
        {
            var choices = await Options("Warehouse managers");
            if (row?.ManagerId is Guid manager && choices.All(x => x.Id != manager))
                choices = [.. choices, new Choice(manager, L("Unavailable manager"))];
            fields.Add(Lookup("Manager", choices, row?.ManagerId));
        }
        var f = Form("Warehouses", "", fields.ToArray());
        if (f is not null)
            await _catalog.SaveWarehouse(new Warehouse
            {
                Id = row?.Id ?? Guid.NewGuid(),
                Code = f[0].Text,
                Name = f[1].Text,
                Address = f[2].Text,
                Description = f[3].Text,
                IsActive = f[4].Value<bool>(),
                ManagerId = f.Count > 5 ? Optional(f[5]) : row?.ManagerId
            });
    }

    private async Task EditPartner(Partner? row, bool customer)
    {
        var baseFields = new List<FormField>
        {
            FormField.Entry("Code", row?.Code), FormField.Entry("Name", row?.Name),
            FormField.Entry("Contact", row?.Contact), FormField.Entry("Tax number", row?.TaxNumber),
            FormField.Entry("Tax office", row?.TaxOffice), FormField.Entry("Email", row?.Email),
            FormField.Entry("Phone", row?.Phone), FormField.Entry("Address", row?.Address),
            FormField.Entry("City", row?.City), FormField.Entry("Country", row?.Country),
            FormField.Entry("Notes", row?.Notes), FormField.Entry("Payment terms (days)", row?.PaymentTermsDays ?? 30),
            Active(row?.IsActive ?? true)
        };
        if (customer)
            baseFields.AddRange([Pick("Customer type", row?.CustomerType ?? CustomerType.Corporate),
                FormField.Entry("First name", row?.FirstName), FormField.Entry("Last name", row?.LastName),
                FormField.Entry("Credit limit", row?.CreditLimit ?? 0), FormField.Entry("Credit currency", row?.CreditCurrency ?? "TRY")]);
        var f = Form(customer ? "Customers" : "Suppliers", "", baseFields.ToArray());
        if (f is null)
            return;
        var terms = f[11].Decimal();
        if (terms is < 0 or > 365 || terms != decimal.Truncate(terms))
            throw new BusinessRuleException("Payment terms must be a whole number between 0 and 365.");
        await _catalog.SavePartner(new Partner
        {
            Id = row?.Id ?? Guid.NewGuid(),
            Type = customer ? PartnerType.Customer : PartnerType.Supplier,
            Code = f[0].Text,
            Name = f[1].Text,
            Contact = f[2].Text,
            TaxNumber = f[3].Text,
            TaxOffice = f[4].Text,
            Email = f[5].Text,
            Phone = f[6].Text,
            Address = f[7].Text,
            City = f[8].Text,
            Country = f[9].Text,
            Notes = f[10].Text,
            PaymentTermsDays = (int)terms,
            IsActive = f[12].Value<bool>(),
            CustomerType = customer ? f[13].Value<CustomerType>() : CustomerType.Corporate,
            FirstName = customer ? f[14].Text : "",
            LastName = customer ? f[15].Text : "",
            CreditLimit = customer ? f[16].Decimal() : 0,
            CreditCurrency = customer ? f[17].Text.Trim().ToUpperInvariant() : "TRY"
        });
    }
}
