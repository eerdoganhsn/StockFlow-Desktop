using Microsoft.Win32;
using StockFlow.Domain;
using StockFlow.Infrastructure;

namespace StockFlow.Desktop;

public sealed partial class ShellViewModel
{
    private async Task ImportBatch(ImportKind kind)
    {
        var file = new OpenFileDialog { Filter = "Import files|*.xlsx;*.csv" };
        if (file.ShowDialog(Owner) != true)
            return;
        var preview = await _documents.PreviewBatch(kind, file.FileName);
        if (preview.Count == 0)
            throw new BusinessRuleException("The file has no import rows.");
        var errors = preview.Where(x => x.Error.Length > 0).ToArray();
        if (errors.Length > 0)
        {
            ReadOnly("Import validation", $"{errors.Length} rows need correction. The first 50 errors are shown.",
                errors.Take(50).Select(x => FormField.Entry($"Row {x.Row} · {x.Label}", x.Error, true)).ToArray());
            if (Confirm("Export the full validation report?"))
                await SaveFile(new ExportTable("Import validation", ["Row", "Record", "Error"],
                    errors.Select(x => new object?[] { x.Row, x.Label, x.Error }).ToArray()));
            return;
        }
        if (Form("Confirm import", $"{preview.Count} records will be posted in one transaction.",
            preview.Take(20).Select(x => FormField.Entry($"Row {x.Row}", x.Label, true)).ToArray()) is not null)
            await Execute("ImportBatch", new { kind, file.FileName }, key => _documents.ImportBatch(key, kind, preview, _stock));
    }
}
