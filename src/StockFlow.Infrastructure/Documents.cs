using System.Globalization;
using System.IO.Compression;
using System.Text;
using ClosedXML.Excel;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using StockFlow.Application;
using StockFlow.Domain;
using ZXing;
using ZXing.Common;

namespace StockFlow.Infrastructure;

public sealed record ExportTable(string Title, string[] Headers, IReadOnlyList<object?[]> Rows, byte[]? Logo = null);
public sealed record ImportRow(int Row, ProductInput? Product, string Error);

public sealed partial class Documents(SqlWork work, Queries queries, CatalogService catalog)
{
    private static readonly string[] ProductColumns = ["Code", "SKU", "Barcode", "Name", "Purchase price", "Selling price", "Tax rate", "Minimum stock"];

    public Task<ExportTable> Inventory(string search, CancellationToken ct = default, bool lowOnly = false, Guid? warehouseId = null) =>
        work.ReadReport(Authorization.CanReadInventoryReport, async (db, _) =>
        {
            var entries = await Queries.StockQuery(db, search, lowOnly, warehouseId).Take(10001).ToListAsync(ct);
            Limit(entries.Count);
            return new ExportTable("Inventory", ["SKU", "Product", "Warehouse", "On hand", "Reserved", "Unit cost", "Value", "Currency"],
                entries.Select(x => new object?[] { x.Sku, x.Product, x.Warehouse, x.OnHand, x.Reserved, x.Cost, x.Value, x.Currency }).ToArray());
        }, ct);

    public Task<ExportTable> TradeReport(OrderKind kind, DateTime from, DateTime to, string search, CancellationToken ct = default, TradeFilter? filter = null) =>
        work.ReadTradeReport(kind, async (db, _) =>
        {
            Queries.DateRange(from, to);
            var entries = await Queries.ReportQuery(db, kind, from, to, search, filter ?? new()).Take(10001).ToListAsync(ct);
            Limit(entries.Count);
            return new ExportTable($"{kind} report", ["UTC date", "Document", "Partner", "Product", "Warehouse", "Event",
                "Quantity", "Net", "Tax", "Unit cost", "Currency"], entries.Select(x =>
                new object?[] { x.Date, x.Document, x.Partner, x.Product, x.Warehouse, x.Kind, x.Quantity, x.Net, x.Tax, x.Cost, x.Currency }).ToArray());
        }, ct);

    public Task<ExportTable> Products(CancellationToken ct = default) => work.Read(Permission.Catalog, async (db, _) =>
    {
        var entries = await db.Products.AsNoTracking().OrderBy(x => x.Sku).Take(10001)
            .Select(x => new { x.Code, x.Sku, x.Barcode, x.Name, x.PurchasePrice, x.SellingPrice, x.TaxRate, x.MinimumStock })
            .ToListAsync(ct);
        Limit(entries.Count);
        return new ExportTable("Products", ProductColumns, entries.Select(x =>
            new object?[] { x.Code, x.Sku, x.Barcode, x.Name, x.PurchasePrice, x.SellingPrice, x.TaxRate, x.MinimumStock }).ToArray());
    }, ct);

    public async Task<ExportTable> Order(Guid id, OrderKind kind, CancellationToken ct = default, bool invoiceStyle = false)
    {
        var order = await queries.Order(id, kind, ct);
        var company = await queries.Company(ct);
        var partner = await work.Read(kind == OrderKind.Sale ? Permission.Sell : Permission.Purchase, (db, _) =>
            db.Partners.AsNoTracking().Where(x => x.Id == order.PartnerId).Select(x => x.Name).SingleAsync(ct), ct);
        var posted = order.Status is OrderStatus.Completed or OrderStatus.PartiallyReturned or OrderStatus.Returned;
        var label = kind == OrderKind.Purchase ? "Purchase order" : !posted ? "Sales order"
            : invoiceStyle ? "Sales invoice-style document" : "Sales receipt";
        return new ExportTable($"{company.Name}\n{label} · {order.Status} · Non-fiscal document\n{company.Address} {company.Phone} {company.Email} {company.TaxOffice} {company.TaxNumber}\n{order.Number}\n{partner} · {order.CreatedAtUtc:yyyy-MM-dd} · {order.Currency}",
            ["SKU", "Product", "Quantity", "Unit price", "Discount", "Net", "Tax", "Total"],
            [.. order.Lines.Select(x => new object?[] { x.Sku, x.ProductName, x.Quantity, x.UnitPrice, x.Discount, x.Net, x.Tax, x.Total }),
             [null, "Total", null, null, order.Lines.Sum(x => x.Discount), order.Lines.Sum(x => x.Net),
                order.Lines.Sum(x => x.Tax), order.Lines.Sum(x => x.Total)]], company.Logo);
    }

    public async Task<ExportTable> ProductTemplate(CancellationToken ct = default)
    {
        await work.Read(Permission.Catalog, (_, _) => Task.FromResult(true), ct);
        return new ExportTable("Products", ProductColumns, []);
    }

    public async Task<IReadOnlyList<ImportRow>> PreviewProducts(string path, CancellationToken ct = default)
    {
        await work.Read(Permission.Catalog, (_, _) => Task.FromResult(true), ct);
        var rows = await Task.Run(() => ReadImportRows(path, ProductColumns, ct), ct);
        var inputs = rows.Skip(1).Where(row => row.Length == ProductColumns.Length).ToArray();
        var codes = inputs.Select(x => x[0].Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var skus = inputs.Select(x => x[1].Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var barcodes = inputs.Select(x => x[2].Trim()).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var existing = await work.Read(Permission.Catalog, async (db, _) =>
        {
            var keys = (Codes: new HashSet<string>(StringComparer.OrdinalIgnoreCase),
                Skus: new HashSet<string>(StringComparer.OrdinalIgnoreCase),
                Barcodes: new HashSet<string>(StringComparer.OrdinalIgnoreCase));
            foreach (var batch in codes.Chunk(500))
                keys.Codes.UnionWith(await db.Products.Where(x => batch.Contains(x.Code)).Select(x => x.Code).ToListAsync(ct));
            foreach (var batch in skus.Chunk(500))
                keys.Skus.UnionWith(await db.Products.Where(x => batch.Contains(x.Sku)).Select(x => x.Sku).ToListAsync(ct));
            foreach (var batch in barcodes.Chunk(500))
                keys.Barcodes.UnionWith(await db.Products.Where(x => x.Barcode != null && batch.Contains(x.Barcode))
                    .Select(x => x.Barcode!).ToListAsync(ct));
            return keys;
        }, ct);
        return await Task.Run<IReadOnlyList<ImportRow>>(() =>
        {
            var preview = new List<ImportRow>();
            for (var index = 1; index < rows.Count; index++)
            {
                ct.ThrowIfCancellationRequested();
                var row = rows[index];
                if (row.Length > 0 && row.All(string.IsNullOrWhiteSpace))
                    continue;
                if (row.Length != ProductColumns.Length || !TryDecimal(row[4], out var buy) || !TryDecimal(row[5], out var sell) ||
                    !TryDecimal(row[6], out var tax) || !TryDecimal(row[7], out var min))
                {
                    preview.Add(new ImportRow(index + 1, null, "Expected eight columns and numeric prices, tax and stock."));
                    continue;
                }

                var product = new ProductInput(null, row[0].Trim(), row[1].Trim(),
                    string.IsNullOrWhiteSpace(row[2]) ? null : row[2].Trim(), row[3].Trim(), buy, sell, tax, min, true);
                var result = new ProductValidator().Validate(product);
                var duplicate = !existing.Codes.Add(product.Code) | !existing.Skus.Add(product.Sku);
                if (product.Barcode is not null)
                    duplicate |= !existing.Barcodes.Add(product.Barcode);

                preview.Add(new ImportRow(index + 1, product, duplicate ? "Duplicate code, SKU or barcode."
                    : string.Join(" ", result.Errors.Select(x => x.ErrorMessage))));
            }
            return preview;
        }, ct);
    }

    public Task<int> ImportProducts(IReadOnlyList<ImportRow> rows, CancellationToken ct = default) => work.Atomic(async db =>
    {
        var actor = await work.Actor(db, Permission.Catalog, ct);
        if (rows.Count is 0 or > 1000 || rows.Any(x => x.Product is null || x.Product.Id is not null || x.Error.Length > 0))
            throw new BusinessRuleException("Resolve all import errors before saving.");
        foreach (var row in rows)
            await catalog.ApplyProduct(db, row.Product!, actor.Id, ct);
        return rows.Count;
    }, ct);

    private static List<string[]> ReadImportRows(string path, string[] headers, CancellationToken ct)
    {
        using var input = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length > 10_000_000)
            throw new BusinessRuleException("Import files must be smaller than 10 MB.");
        var extension = Path.GetExtension(path).ToUpperInvariant();
        if (extension == ".XLSX")
        {
            ValidateWorkbookPackage(input, ct);
            input.Position = 0;
        }
        var rows = extension switch
        {
            ".XLSX" => WorkbookRows(input, headers.Length, ct),
            ".CSV" => CsvRows(input, ct),
            _ => throw new BusinessRuleException("Choose a CSV or XLSX import file.")
        };
        if (rows.Count == 0 || !rows[0].SequenceEqual(headers, StringComparer.OrdinalIgnoreCase))
            throw new BusinessRuleException("Use the StockFlow import template headers.");
        return rows;
    }

    private static void ValidateWorkbookPackage(Stream input, CancellationToken ct)
    {
        const int maxExpandedBytes = 30_000_000;
        using var archive = new ZipArchive(input, ZipArchiveMode.Read, leaveOpen: true);
        if (archive.Entries.Count > 1000 || archive.Entries.Sum(x => (decimal)x.Length) > maxExpandedBytes)
            throw new BusinessRuleException("The workbook is too large to import.");
        var buffer = new byte[32768];
        var expanded = 0;
        foreach (var entry in archive.Entries)
        {
            ct.ThrowIfCancellationRequested();
            if (entry.FullName.Replace('\\', '/').TrimStart('/').StartsWith("xl/externalLinks/", StringComparison.OrdinalIgnoreCase))
                throw new BusinessRuleException("Remove external workbook links before importing.");
            using var content = entry.Open();
            int read;
            while ((read = content.Read(buffer)) != 0)
            {
                ct.ThrowIfCancellationRequested();
                expanded += read;
                if (expanded > maxExpandedBytes)
                    throw new BusinessRuleException("The workbook is too large to import.");
            }
        }
    }

    private static List<string[]> WorkbookRows(Stream input, int columns, CancellationToken ct)
    {
        using var workbook = new XLWorkbook(input);
        var sheet = workbook.Worksheets.First();
        var lastRow = sheet.LastRowUsed()?.RowNumber() ?? 0;
        if (lastRow > 1001)
            throw new BusinessRuleException("Import at most 1,000 products per file.");
        if (sheet.LastColumnUsed()?.ColumnNumber() > columns)
            throw new BusinessRuleException("Use the StockFlow import template columns.");
        var result = new List<string[]>();
        for (var index = 1; index <= lastRow; index++)
        {
            ct.ThrowIfCancellationRequested();
            var row = sheet.Row(index);
            var cells = Enumerable.Range(1, columns).Select(column => row.Cell(column)).ToArray();
            result.Add(cells.Any(cell => cell.HasFormula) ? [] : cells.Select(cell => cell.DataType == XLDataType.Number
                ? cell.GetDouble().ToString(CultureInfo.InvariantCulture) : cell.GetString()).ToArray());
        }
        return result;
    }

    private static List<string[]> CsvRows(Stream input, CancellationToken ct)
    {
        using var parser = new Microsoft.VisualBasic.FileIO.TextFieldParser(input);
        parser.SetDelimiters(",");
        parser.HasFieldsEnclosedInQuotes = true;
        var result = new List<string[]>();
        while (!parser.EndOfData && result.Count < 1002)
        {
            ct.ThrowIfCancellationRequested();
            result.Add(parser.ReadFields() ?? []);
        }
        if (result.Count > 1001)
            throw new BusinessRuleException("Import at most 1,000 products per file.");
        return result;
    }

    private static bool TryDecimal(string value, out decimal result) => decimal.TryParse(value,
        NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out result);

    public static void Save(ExportTable table, string path)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var staging = Path.Combine(folder, $"{Guid.NewGuid():N}.tmp");
        try
        {
            switch (Path.GetExtension(path).ToUpperInvariant())
            {
                case ".XLSX":
                    SaveExcel(table, staging);
                    break;
                case ".CSV":
                    SaveCsv(table, staging);
                    break;
                case ".PDF":
                    SavePdf(table, staging);
                    break;
                default:
                    throw new BusinessRuleException("Choose Excel, CSV or PDF.");
            }
            File.Move(staging, path, overwrite: true);
        }
        finally
        {
            File.Delete(staging);
        }
    }

    private static void SaveExcel(ExportTable table, string path)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.AddWorksheet("StockFlow");
        for (var col = 0; col < table.Headers.Length; col++)
            sheet.Cell(1, col + 1).Value = table.Headers[col];
        if (table.Rows.Count > 0)
        {
            sheet.Cell(2, 1).InsertData(table.Rows.Select(row => row.Select(value =>
                value is decimal or DateTime ? value : Display(value)).ToArray()));
            sheet.Range(1, 1, table.Rows.Count + 1, table.Headers.Length).SetAutoFilter();
        }
        sheet.Row(1).Style.Fill.BackgroundColor = XLColor.FromHtml("#272B33");
        sheet.Row(1).Style.Font.FontColor = XLColor.White;
        sheet.Row(1).Style.Font.Bold = true;
        sheet.SheetView.FreezeRows(1);
        sheet.Columns(1, table.Headers.Length).AdjustToContents(1, Math.Min(100, table.Rows.Count + 1), 10, 40);
        using var output = File.Create(path);
        workbook.SaveAs(output);
    }

    private static void SaveCsv(ExportTable table, string path)
    {
        using var writer = new StreamWriter(path, false, new UTF8Encoding(true));
        writer.WriteLine(string.Join(",", table.Headers.Select(Csv)));
        foreach (var row in table.Rows)
            writer.WriteLine(string.Join(",", row.Select(Csv)));
    }

    private static string Csv(object? value)
    {
        var text = Display(value);
        if (value is string && SpreadsheetTextPrefixNeeded(text))
            text = "'" + text;
        return "\"" + text.Replace("\"", "\"\"") + "\"";
    }

    private static bool SpreadsheetTextPrefixNeeded(string value)
    {
        foreach (var character in value)
        {
            if (character is '\t' or '\r' or '\n')
                return true;
            if (!char.IsWhiteSpace(character) && !char.IsControl(character) &&
                char.GetUnicodeCategory(character) != UnicodeCategory.Format)
                return character is '=' or '+' or '-' or '@' or '＝' or '＋' or '－' or '＠';
        }
        return false;
    }

    private static void SavePdf(ExportTable table, string path)
    {
        if (table.Rows.Count > 1500)
            throw new BusinessRuleException("Narrow the report to at most 1,500 rows for PDF.");
        ConfigurePdfLicense();
        Document.Create(document => document.Page(page =>
        {
            page.Size(table.Headers.Length > 7 ? PageSizes.A4.Landscape() : PageSizes.A4);
            page.Margin(28);
            page.DefaultTextStyle(TextStyle.Default.FontSize(9));
            page.Header().PaddingBottom(12).Row(row =>
            {
                row.RelativeItem().Text(table.Title).FontSize(15).SemiBold();
                if (table.Logo is not null)
                    row.ConstantItem(100).Height(58).Image(table.Logo).FitArea();
            });
            page.Content().Table(body =>
            {
                body.ColumnsDefinition(columns =>
                {
                    foreach (var header in table.Headers)
                        columns.RelativeColumn(header == "Document" ? 2 : 1);
                });
                body.Header(header =>
                {
                    foreach (var label in table.Headers)
                        header.Cell().Background(Colors.Grey.Darken4).Padding(5).Text(label).FontColor(Colors.White);
                });
                foreach (var row in table.Rows)
                    foreach (var value in row)
                        body.Cell().BorderBottom(0.5f).BorderColor(Colors.Grey.Lighten2).Padding(4).Text(Display(value));
            });
            page.Footer().AlignRight().Text(text =>
            {
                text.Span("StockFlow  •  ");
                text.CurrentPageNumber();
                text.Span(" / ");
                text.TotalPages();
            });
        })).GeneratePdf(path);
    }

    public static ZXing.Rendering.PixelData Barcode(string value, string format)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 96 || (format != "QR" && !BarcodeRules.IsValid(value))
            || format == "EAN-13" && (value.Length != 13 || !value.All(char.IsAsciiDigit)))
            throw new BusinessRuleException("Enter a valid barcode for this format.");
        var writer = new BarcodeWriterPixelData
        {
            Format = format switch { "QR" => BarcodeFormat.QR_CODE, "EAN-13" => BarcodeFormat.EAN_13, _ => BarcodeFormat.CODE_128 },
            Options = format == "QR"
                ? new ZXing.QrCode.QrCodeEncodingOptions { Width = 260, Height = 260, Margin = 12, CharacterSet = "UTF-8" }
                : new EncodingOptions { Width = 650, Height = 150, Margin = 12 }
        };
        return writer.Write(value);
    }

    private static void ConfigurePdfLicense() =>
        QuestPDF.Settings.License = Environment.GetEnvironmentVariable("STOCKFLOW_PDF_LICENSE") switch
        {
            "Professional" => LicenseType.Professional,
            "Enterprise" => LicenseType.Enterprise,
            _ => LicenseType.Community
        };

    private static string Display(object? value) => value switch
    {
        DateTime date => date.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => value?.ToString() ?? ""
    };

    private static void Limit(int count)
    {
        if (count > 10000)
            throw new BusinessRuleException("Narrow the report to at most 10,000 rows.");
    }
}
