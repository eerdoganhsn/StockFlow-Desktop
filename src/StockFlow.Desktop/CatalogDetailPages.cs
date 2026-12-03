using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using StockFlow.Application;
using StockFlow.Domain;
using StockFlow.Infrastructure;

namespace StockFlow.Desktop;

public sealed partial class ShellViewModel
{
    private async Task ProductDetails()
    {
        var row = Require<Product>();
        var detail = await _catalog.Details(row.Id);
        if (detail.Picture is not null && Confirm("Open product picture?"))
        {
            using var source = new MemoryStream(detail.Picture);
            var bitmap = BitmapFrame.Create(source, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var view = new Window
            {
                Owner = Owner,
                Title = row.Name,
                Width = 530,
                Height = 500,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Content = new Image { Source = bitmap, Margin = new Thickness(24) }
            };
            view.ShowDialog();
        }
        ReadOnly("Details", $"{row.Sku} · {row.Name}", [
            FormField.Entry("Description", row.Description, true),
            .. detail.Stock.Select(x => FormField.Entry(x.Warehouse, $"{x.OnHand:0.####} {L("On hand")} · {x.Reserved:0.####} {L("Reserved")}", true)),
            .. detail.Movements.Select(x => FormField.Entry("Stock movements", $"{x.CreatedAtUtc.ToLocalTime():g} · {x.Type} · {x.Quantity:0.####}", true)),
            .. detail.TradeHistory.Select(x => FormField.Entry("Order history", x, true))]);
    }

    private async Task Picture()
    {
        var row = Require<Product>();
        var actions = row.ImagePath is null ? new[] { L("Choose file") } : new[] { L("Choose file"), L("Remove picture") };
        var choice = Form("Product picture", "", FormField.Pick("Action", actions, actions[0]));
        if (choice is null)
            return;
        if (actions.Length > 1 && choice[0].Value<string>() == actions[1])
        {
            if (Confirm("Remove this product picture?"))
                await _catalog.SavePicture(row.Id, null);
            return;
        }

        var file = new OpenFileDialog { Filter = "Images|*.png;*.jpg;*.jpeg" };
        if (file.ShowDialog(Owner) != true)
            return;
        var image = await Task.Run(() => NormalizeImage(file.FileName));
        await _catalog.SavePicture(row.Id, image);
    }

    private static byte[] NormalizeImage(string path)
    {
        if (new FileInfo(path).Length > 8_000_000)
            throw new BusinessRuleException("Choose an image under 8 MB.");
        using var input = File.OpenRead(path);
        var decoder = BitmapDecoder.Create(input, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
        var frame = decoder.Frames[0];
        if (frame.PixelWidth is < 1 or > 4096 || frame.PixelHeight is < 1 or > 4096)
            throw new BusinessRuleException("Choose an image within 4096 pixels on either side.");
        var scale = Math.Min(1, 600d / Math.Max(frame.PixelWidth, frame.PixelHeight));
        var picture = new TransformedBitmap(frame, new System.Windows.Media.ScaleTransform(scale, scale));
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(picture));
        using var output = new MemoryStream();
        encoder.Save(output);
        return output.ToArray();
    }

    private async Task SaveLabels()
    {
        var product = Require<Product>();
        var fields = Form("Labels PDF", "", FormField.Entry("Barcode", product.Barcode ?? product.Sku),
            FormField.Pick("Format", new[] { "Code 128", "EAN-13", "QR" }, "Code 128"), FormField.Entry("Copies", 12));
        if (fields is null)
            return;
        var copies = fields[2].Decimal();
        if (copies is < 1 or > 42 || copies != decimal.Truncate(copies))
            throw new BusinessRuleException("Enter a whole number from 1 to 42.");
        var file = new SaveFileDialog { FileName = "StockFlow-Labels", Filter = "PDF document|*.pdf" };
        if (file.ShowDialog(Owner) != true)
            return;
        await Task.Run(() =>
        {
            var pixels = Documents.Barcode(fields[0].Text, fields[1].Value<string>());
            var bitmap = BitmapSource.Create(pixels.Width, pixels.Height, 96, 96, System.Windows.Media.PixelFormats.Bgra32,
                null, pixels.Pixels, pixels.Width * 4);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var encoded = new MemoryStream();
            encoder.Save(encoded);
            Documents.SaveBarcodeLabels(fields[0].Text, product.Name, encoded.ToArray(), (int)copies, file.FileName);
        });
        if (Confirm("Open the saved PDF?"))
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(file.FileName) { UseShellExecute = true });
    }

    private async Task ConvertUnits()
    {
        var units = await _catalog.Choices("Units");
        var selected = SelectedRow?.Item as Unit;
        var f = Form("Convert quantity", "", FormField.Pick("From", units, units.FirstOrDefault(x => x.Id == selected?.Id)),
            FormField.Pick("To", units), FormField.Entry("Quantity", 1));
        if (f is not null)
        {
            var result = await _catalog.ConvertQuantity(f[0].Value<Choice>().Id, f[1].Value<Choice>().Id, f[2].Decimal());
            ReadOnly("Convert quantity", "", FormField.Entry("Result", result.ToString("0.####"), true));
        }
    }

    private async Task PartnerDetails()
    {
        var row = Require<Partner>();
        var detail = await _catalog.PartnerDetails(row.Type, row.Id);
        ReadOnly("Details", $"{row.Code} · {row.Name}", [
            FormField.Entry("Notes", row.Notes, true),
            .. detail.Accounts.Select(x => FormField.Entry("Balance", x, true)),
            .. detail.Orders.Select(x => FormField.Entry("Order history", x, true)),
            .. detail.Payments.Select(x => FormField.Entry("Payments", x, true)),
            .. detail.Products.Select(x => FormField.Entry("Product", x, true))]);
    }
}
