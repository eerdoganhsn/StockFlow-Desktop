# Third-party software

StockFlow Desktop has its own source licensing decision. The components listed here retain their original terms and copyrights. The Windows package includes a runtime component inventory in `third-party/DEPENDENCIES.txt` and preserves package-supplied licenses and notices under `third-party/`, including QuestPDF's bundled dependency notices and the .NET runtime notices.

| Component | Role and attribution |
| --- | --- |
| .NET, WPF, EF Core, ASP.NET Core Identity, Microsoft.Data.SqlClient and Windows SDK components | Microsoft runtime, Windows presentation, persistence and identity. The inventory distinguishes Microsoft open-source packages and packages that carry their own redistribution terms. [Microsoft .NET](https://dotnet.microsoft.com/) |
| CommunityToolkit.Mvvm | MVVM source generators and commands. .NET Foundation and contributors, MIT. [Community Toolkit](https://github.com/CommunityToolkit/dotnet) |
| LiveCharts2, SkiaSharp, HarfBuzz and OpenTK | Charting, native graphics and fonts. See their published licenses and native asset notices. [LiveCharts2](https://github.com/Live-Charts/LiveCharts2) · [SkiaSharp](https://github.com/mono/SkiaSharp) · [OpenTK](https://github.com/opentk/opentk) |
| ClosedXML and Open XML SDK | Spreadsheet parsing and generation. MIT terms from the respective upstream authors. [ClosedXML](https://github.com/ClosedXML/ClosedXML) · [Open XML SDK](https://github.com/dotnet/Open-XML-SDK) |
| QuestPDF | PDF generation. Copyright Marcin Ziąbek and QuestPDF contributors. Its pinned package contains the governing terms and third-party notices. The Community License is eligibility-based and allows compiled redistribution as a component under its terms. Select the configured license mode for the applicable use. [QuestPDF license](https://www.questpdf.com/license/community.html) · [License selection](https://www.questpdf.com/license/guide.html) |
| ZXing.Net, FluentValidation, and Serilog | Barcode handling, input validation, and local logging. Apache-2.0 terms from the respective upstream authors. [ZXing.Net](https://github.com/micjahn/ZXing.Net) · [FluentValidation](https://github.com/FluentValidation/FluentValidation) · [Serilog](https://github.com/serilog/serilog) |
| Inno Setup | Jordan Russell, Martijn Laan, and contributors. Used to build the installer. Its compiler is separate from the application package. [Inno Setup](https://jrsoftware.org/inno-setup) |

The tests use xUnit, Testcontainers for .NET, Moq, and their dependencies. SQL Server and Docker are separate prerequisites with their own terms. They are supplied independently of the StockFlow Windows package.
