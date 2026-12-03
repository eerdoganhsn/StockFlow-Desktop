using System.IO;
using ClosedXML.Excel;
using StockFlow.Infrastructure;
using Xunit;

namespace StockFlow.UnitTests;

public sealed class ExportSecurityTests
{
    [Fact]
    public void Spreadsheet_exports_keep_formula_like_text_inert_and_amounts_numeric()
    {
        var directory = Directory.CreateTempSubdirectory("StockFlow-export-");
        var csv = Path.Combine(directory.FullName, "review.csv");
        var xlsx = Path.Combine(directory.FullName, "review.xlsx");
        var table = new ExportTable("Review", ["Product", "Amount"],
            [["=1+1", -12.50m], [" \tlabel", 42m], ["\u200B＋2", 1m], ["Example", 1m]]);
        try
        {
            Documents.Save(table, csv);
            var lines = File.ReadAllLines(csv);
            Assert.Equal("\"'=1+1\",\"-12.50\"", lines[1]);
            Assert.StartsWith("\"' \tlabel\"", lines[2]);
            Assert.StartsWith("\"'\u200B＋2\"", lines[3]);
            Assert.StartsWith("\"Example\"", lines[4]);
            Documents.Save(table, xlsx);
            using var workbook = new XLWorkbook(xlsx);
            var sheet = workbook.Worksheet(1);
            Assert.False(sheet.Cell(2, 1).HasFormula);
            Assert.Equal("=1+1", sheet.Cell(2, 1).GetString());
            Assert.Equal(XLDataType.Number, sheet.Cell(2, 2).DataType);
            Assert.Equal(-12.5, sheet.Cell(2, 2).GetDouble());
        }
        finally
        {
            File.Delete(csv);
            File.Delete(xlsx);
            directory.Delete();
        }
    }
}
