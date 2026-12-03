using StockFlow.Domain;
using StockFlow.Infrastructure;
using Xunit;
using ZXing;

namespace StockFlow.UnitTests;

public sealed class BarcodeRoundTripTests
{
    [Theory]
    [InlineData("Code 128", "STOCKFLOW-2026-001", BarcodeFormat.CODE_128)]
    [InlineData("EAN-13", "4006381333931", BarcodeFormat.EAN_13)]
    [InlineData("QR", "StockFlow / İstanbul / ölçü / ışıltı", BarcodeFormat.QR_CODE)]
    public void Generated_code_decodes_to_original_value(string format, string value, BarcodeFormat expectedFormat)
    {
        var pixels = Documents.Barcode(value, format);
        var source = new RGBLuminanceSource(pixels.Pixels, pixels.Width, pixels.Height, RGBLuminanceSource.BitmapFormat.BGRA32);
        var decoder = new BarcodeReaderGeneric();
        decoder.Options.PossibleFormats = [expectedFormat];
        decoder.Options.TryHarder = true;
        var result = decoder.Decode(source);

        Assert.NotNull(result);
        Assert.Equal(expectedFormat, result.BarcodeFormat);
        Assert.Equal(value, result.Text);
    }

    [Fact]
    public void Invalid_EAN_checksum_is_rejected() =>
        Assert.Throws<BusinessRuleException>(() => Documents.Barcode("4006381333932", "EAN-13"));
}
