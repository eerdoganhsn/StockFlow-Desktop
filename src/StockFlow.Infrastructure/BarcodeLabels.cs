using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using StockFlow.Domain;

namespace StockFlow.Infrastructure;

public sealed partial class Documents
{
    public static void SaveBarcodeLabels(string code, string caption, byte[] barcode, int count, string path)
    {
        if (count is < 1 or > 42 || barcode.Length is < 24 or > 1_000_000)
            throw new BusinessRuleException("Generate between 1 and 42 labels.");
        ConfigurePdfLicense();
        var folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var staging = Path.Combine(folder, $"{Guid.NewGuid():N}.tmp");
        try
        {
            Document.Create(document => document.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(28);
                page.DefaultTextStyle(TextStyle.Default.FontSize(9));
                page.Content().Table(table =>
                {
                    table.ColumnsDefinition(columns =>
                    {
                        columns.RelativeColumn();
                        columns.RelativeColumn();
                        columns.RelativeColumn();
                    });
                    for (var i = 0; i < count; i++)
                    {
                        table.Cell().Border(0.5f).BorderColor(Colors.Grey.Lighten2).Padding(6).Height(74).Column(label =>
                        {
                            label.Item().Height(42).AlignCenter().Image(barcode).FitArea();
                            label.Item().AlignCenter().Text(code).FontSize(8);
                            label.Item().AlignCenter().Text(caption.Length > 26 ? caption[..25] + "…" : caption).FontSize(8);
                        });
                    }
                });
            })).GeneratePdf(staging);
            File.Move(staging, path, overwrite: true);
        }
        finally { File.Delete(staging); }
    }
}
