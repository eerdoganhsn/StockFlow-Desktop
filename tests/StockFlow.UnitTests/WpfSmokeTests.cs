using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StockFlow.Desktop;
using StockFlow.Infrastructure;
using Testcontainers.MsSql;
using Xunit;
using Xunit.Abstractions;

namespace StockFlow.UnitTests;

public sealed class WpfSmokeFactAttribute : FactAttribute
{
    public WpfSmokeFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("STOCKFLOW_WPF_SMOKE") != "1")
            Skip = "Set STOCKFLOW_WPF_SMOKE=1 on Windows with Docker to exercise the seeded WPF application.";
    }
}

public sealed partial class WpfSmokeTests(ITestOutputHelper output)
{
    [WpfSmokeFact]
    public async Task Window_renders_and_commands_load_the_seeded_dashboard()
    {
        await using var server = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest")
            .WithPassword($"Tmp!{Guid.NewGuid():N}").Build();
        await server.StartAsync();
        var connection = new SqlConnectionStringBuilder(server.GetConnectionString()) { InitialCatalog = "StockFlowDemo" };
        using var services = new ServiceCollection().AddDbContextFactory<StockFlowDb>(x => x.UseSqlServer(connection.ConnectionString))
            .BuildServiceProvider();
        var factory = services.GetRequiredService<IDbContextFactory<StockFlowDb>>();
        var session = new Session(TimeProvider.System);
        var work = new SqlWork(factory, session, TimeProvider.System);
        var identity = new IdentityService(work, session);
        var stock = new StockEngine(work);
        var trade = new TradeService(work, stock);
        var setup = new Provisioning(factory, work);
        var password = $"Demo-{Guid.NewGuid():N}";
        if (Environment.GetEnvironmentVariable("STOCKFLOW_PUBLISHED_EXE") is { Length: > 0 } release &&
            Path.GetDirectoryName(release) is { } releaseFolder &&
            Path.Combine(releaseFolder, "database", "StockFlow.sql") is { } migration && File.Exists(migration))
        {
            await ApplyPublishedMigrations(server.GetConnectionString(), connection.ConnectionString, migration);
            await using var migrated = await factory.CreateDbContextAsync();
            Assert.Empty(await migrated.Database.GetPendingMigrationsAsync());
            output.WriteLine("The packaged SQL migration script applied twice to the disposable demo with no pending migrations.");
        }
        else
            await setup.Migrate();
        await setup.SeedDemo(password);

        var runtimeConnection = await CreateRuntimeConnection(connection);
        using var runtime = new ServiceCollection().AddDbContextFactory<StockFlowDb>(x => x.UseSqlServer(runtimeConnection))
            .BuildServiceProvider();
        var runtimeFactory = runtime.GetRequiredService<IDbContextFactory<StockFlowDb>>();
        work = new SqlWork(runtimeFactory, session, TimeProvider.System);
        identity = new IdentityService(work, session);
        stock = new StockEngine(work);
        trade = new TradeService(work, stock);
        var startupTime = System.Diagnostics.Stopwatch.StartNew();
        var firstProcess = await CheckPublishedApp(runtimeConnection);
        startupTime.Stop();
        if (firstProcess.HasValue)
        {
            output.WriteLine($"Published startup and shutdown: {startupTime.Elapsed.TotalMilliseconds:F0} ms.");
            await VerifyFirstRun(connection.ConnectionString, runtimeConnection);
        }

        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    var app = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                    app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/StockFlow.Desktop;component/Theme.xaml", UriKind.Relative) });
                    var catalog = new CatalogService(work);
                    var queries = new Queries(work);
                    var dialogs = new AuditDialogs();
                    var model = new ShellViewModel(identity, catalog, queries, trade, stock, new WarehouseService(work, stock),
                        new Documents(work, queries, catalog), new BackupService(work), dialogs);
                    var window = new MainWindow(model) { Width = 1260, Height = 790, ShowInTaskbar = false };
                    app.MainWindow = window;
                    window.Show();
                    var nativeWindow = Assert.IsType<HwndSource>(PresentationSource.FromVisual(window));
                    nativeWindow.AddHook(AllowReviewWindowBeyondMonitor);
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    foreach (var size in ReviewSizes)
                    {
                        await SetViewport(window, size);
                        Capture(window, $"matrix/{size.Width}x{size.Height}/login-light.png");
                        model.ToggleThemeCommand.Execute(null);
                        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                        Capture(window, $"matrix/{size.Width}x{size.Height}/login-dark.png");
                        model.ToggleThemeCommand.Execute(null);
                    }
                    await SetViewport(window, ReviewSizes[0]);
                    Capture(window, "login.png");
                    model.IdentityText = "admin@stockflow.local";
                    await model.SignInCommand.ExecuteAsync(password);
                    Assert.True(model.SignedIn);
                    Assert.Equal("Ready", model.Status);
                    Assert.Equal("Dashboard", model.Title);
                    Assert.Contains(model.Metrics, x => x.Label == "Products" && x.Value == "100");
                    Assert.NotEmpty(model.Series);
                    await Task.Delay(750);
                    Capture(window, "dashboard.png");
                    var products = model.Navigation.SelectMany(g => g.Items).Single(x => x.Key == "Products");
                    await InvokeAutomationButton(window, products.Command);
                    Assert.Equal(50, model.Rows.Count);
                    Assert.True(model.CanNext);
                    Capture(window, "products.png");
                    var pos = model.Navigation.SelectMany(g => g.Items).Single(x => x.Key == "Point of sale");
                    await InvokeAutomationButton(window, pos.Command);
                    Assert.True(model.IsPos);
                    Assert.NotEmpty(model.PosWarehouses);
                    await model.ScanCommand.ExecuteAsync("SF2026-002");
                    Assert.True(model.Cart.Count == 1, model.Status);
                    Assert.Equal("SF-002", Assert.Single(model.Cart).Sku);
                    Assert.Equal("", model.SearchText);
                    Assert.Equal("46.80 TRY", model.CartTotal);
                    Assert.Equal(Color.FromRgb(243, 244, 245), ((SolidColorBrush)window.Background).Color);
                    Assert.Equal("en-US", window.Language.IetfLanguageTag, ignoreCase: true);
                    await InvokeAutomationButton(window, model.ToggleLanguageCommand);
                    Assert.Equal("Sat\u0131\u015f Noktas\u0131", model.Title);
                    Assert.Equal("tr-TR", window.Language.IetfLanguageTag, ignoreCase: true);
                    await InvokeAutomationButton(window, model.ToggleThemeCommand);
                    Assert.Equal(Color.FromRgb(23, 26, 31), ((SolidColorBrush)window.Background).Color);
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    Capture(window, "pos-turkish-dark.png");
                    VerifyLabels();
                    await InvokeAutomationButton(window, model.ToggleLanguageCommand);
                    await InvokeAutomationButton(window, model.ToggleThemeCommand);
                    Assert.Equal("Point of sale", model.Title);
                    Assert.Equal("en-US", window.Language.IetfLanguageTag, ignoreCase: true);
                    Assert.Equal(Color.FromRgb(243, 244, 245), ((SolidColorBrush)window.Background).Color);
                    output.WriteLine("WPF automation peers verified English and Turkish window language and applied light/dark background brushes.");
                    await CaptureResolutionMatrix(window, model);
                    await CaptureNativeDialogs(window);
                    await ExerciseAuditWorkflow(window, model, dialogs, password);
                    window.Close();
                    app.Shutdown();
                    completion.TrySetResult();
                }
                catch (Exception error) { completion.TrySetException(error); }
                finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
            });
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        await completion.Task.WaitAsync(TimeSpan.FromMinutes(3));
        var restartTime = System.Diagnostics.Stopwatch.StartNew();
        var secondProcess = await CheckPublishedApp(runtimeConnection);
        if (firstProcess.HasValue)
        {
            Assert.NotNull(secondProcess);
            Assert.NotEqual(firstProcess, secondProcess);
        }

        var restartSession = new Session(TimeProvider.System);
        var restartedWork = new SqlWork(runtimeFactory, restartSession, TimeProvider.System);
        await new IdentityService(restartedWork, restartSession).Login("admin@stockflow.local", password);
        var restartedQueries = new Queries(restartedWork);
        var stockBalances = (await restartedQueries.Inventory("AUDIT-001", 0)).Items.ToDictionary(x => x.Warehouse, x => x.OnHand);
        Assert.Equal(70m, stockBalances["Central Distribution"]);
        Assert.Equal(27m, stockBalances["North Depot"]);
        await using var verification = await runtimeFactory.CreateDbContextAsync();
        var orderId = await verification.OrderLines.Where(line => line.Sku == "AUDIT-001" &&
            verification.Orders.Any(order => order.Id == line.OrderId && order.Kind == StockFlow.Domain.OrderKind.Sale))
            .Select(line => line.OrderId).SingleAsync();
        Assert.Equal(22m, await verification.Ledger.Where(entry => entry.OrderId == orderId).SumAsync(entry => entry.Amount));
        Assert.Equal(StockFlow.Domain.OrderStatus.PartiallyReturned,
            await verification.Orders.Where(order => order.Id == orderId).Select(order => order.Status).SingleAsync());
        restartTime.Stop();
        output.WriteLine($"Restart and fresh-session persistence verification: {restartTime.Elapsed.TotalMilliseconds:F0} ms; product AUDIT-001 persisted stock of 70/27, partially returned sale and TRY 22 balance. Published process restart exercised: {secondProcess.HasValue}.");
    }

    private static async Task<string> CreateRuntimeConnection(SqlConnectionStringBuilder connection)
    {
        var password = $"Runtime!{Guid.NewGuid():N}";
        await using var administrator = new SqlConnection(connection.ConnectionString);
        await administrator.OpenAsync();
        await using var sql = administrator.CreateCommand();
        sql.CommandText = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "runtime-role.sql"));
        await sql.ExecuteNonQueryAsync();
        sql.CommandText = $"CREATE LOGIN [stockflow_runtime] WITH PASSWORD = '{password}'; " +
            "CREATE USER [stockflow_runtime] FOR LOGIN [stockflow_runtime]; " +
            "ALTER ROLE StockFlowRuntime ADD MEMBER [stockflow_runtime];";
        await sql.ExecuteNonQueryAsync();
        return new SqlConnectionStringBuilder(connection.ConnectionString) { UserID = "stockflow_runtime", Password = password }.ConnectionString;
    }

    private async Task VerifyFirstRun(string administratorConnection, string runtimeConnection)
    {
        var profile = Directory.CreateTempSubdirectory("StockFlow-first-run-");
        try
        {
            var path = Path.Combine(profile.FullName, "connection.bin");
            Assert.NotNull(await CheckPublishedApp(null, profile.FullName, "Database connection"));
            Assert.False(File.Exists(path));
            await Assert.ThrowsAsync<StockFlow.Domain.BusinessRuleException>(() =>
                App.SaveVerifiedConnection(path, administratorConnection));
            Assert.False(File.Exists(path));
            await App.SaveVerifiedConnection(path, runtimeConnection);
            var bytes = await File.ReadAllBytesAsync(path);
            Assert.False(bytes.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(runtimeConnection)));
            Assert.NotNull(await CheckPublishedApp(null, profile.FullName));
            output.WriteLine("Fresh profile opened Database connection, rejected the administrator principal, saved the restricted connection with DPAPI, and opened sign-in after restart.");
        }
        finally
        {
            foreach (var file in profile.EnumerateFiles())
                file.Delete();
            profile.Delete();
        }
    }

    private static async Task ApplyPublishedMigrations(string masterConnection, string demoConnection, string script)
    {
        await using (var master = new SqlConnection(masterConnection))
        {
            await master.OpenAsync();
            await using var create = master.CreateCommand();
            create.CommandText = "CREATE DATABASE [StockFlowDemo];";
            await create.ExecuteNonQueryAsync();
        }
        var batches = Regex.Split(await File.ReadAllTextAsync(script), @"^\s*GO\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase);
        await using var demo = new SqlConnection(demoConnection);
        await demo.OpenAsync();
        await using var command = demo.CreateCommand();
        command.CommandTimeout = 120;
        foreach (var _ in Enumerable.Range(0, 2))
            foreach (var batch in batches.Where(batch => !string.IsNullOrWhiteSpace(batch)))
            {
                command.CommandText = batch;
                await command.ExecuteNonQueryAsync();
            }
    }

    private static async Task<int?> CheckPublishedApp(string? connection, string? profile = null, string expectedTitle = "StockFlow Desktop")
    {
        if (Environment.GetEnvironmentVariable("STOCKFLOW_PUBLISHED_EXE") is not { Length: > 0 } executable)
            return null;
        var options = new System.Diagnostics.ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            WindowStyle = System.Diagnostics.ProcessWindowStyle.Normal
        };
        if (connection is null)
            options.Environment.Remove("STOCKFLOW_SQL");
        else
            options.Environment["STOCKFLOW_SQL"] = connection;
        if (profile is not null)
            options.Environment["STOCKFLOW_DATA_DIR"] = profile;
        options.Environment["STOCKFLOW_LOG_DIR"] = Path.Combine(Path.GetDirectoryName(executable)!, "..", "smoke-logs");
        using var process = System.Diagnostics.Process.Start(options) ?? throw new InvalidOperationException("Published app failed to start.");
        try
        {
            var time = System.Diagnostics.Stopwatch.StartNew();
            while (time.Elapsed < TimeSpan.FromSeconds(25) && !process.HasExited)
            {
                process.Refresh();
                if (process.MainWindowTitle == expectedTitle)
                    return process.Id;
                if (process.MainWindowTitle == "StockFlow Desktop startup error")
                    throw new InvalidOperationException("Published app displayed its startup error.");
                await Task.Delay(250);
            }
            throw new InvalidOperationException($"Published app did not open the expected window '{expectedTitle}'.");
        }
        finally
        {
            if (!process.HasExited)
            {
                if (!process.CloseMainWindow())
                    process.Kill();
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                try { await process.WaitForExitAsync(timeout.Token); }
                catch (OperationCanceledException) { process.Kill(); }
            }
        }
    }

    private static void VerifyLabels()
    {
        var pixels = Documents.Barcode("SF2026-002", "Code 128");
        var barcode = BitmapSource.Create(pixels.Width, pixels.Height, 96, 96, PixelFormats.Bgra32, null, pixels.Pixels, pixels.Width * 4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(barcode));
        using var png = new MemoryStream();
        encoder.Save(png);
        var path = Path.Combine(Path.GetTempPath(), $"StockFlow-Labels-{Guid.NewGuid():N}.pdf");
        try
        {
            Documents.SaveBarcodeLabels("SF2026-002", "Compact Keyboard 002", png.ToArray(), 12, path);
            Assert.StartsWith("%PDF", System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(path)));
        }
        finally { File.Delete(path); }
    }

    private static void Capture(Window window, string name)
    {
        if (Environment.GetEnvironmentVariable("STOCKFLOW_SCREENSHOTS") is not { Length: > 0 } output)
            return;
        var content = (FrameworkElement)window.Content;
        content.UpdateLayout();
        var dpi = VisualTreeHelper.GetDpi(content);
        var bitmap = new RenderTargetBitmap((int)Math.Round(content.ActualWidth * dpi.DpiScaleX),
            (int)Math.Round(content.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        bitmap.Render(content);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        var destination = Path.Combine(output, name);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        using var stream = File.Create(destination);
        encoder.Save(stream);
    }

    private static readonly (int Width, int Height)[] ReviewSizes = [(1366, 768), (1920, 1080), (2560, 1440)];

    private static IntPtr AllowReviewWindowBeyondMonitor(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int getMinMaxInfo = 0x0024;
        if (message == getMinMaxInfo)
        {
            // MINMAXINFO contains five POINTs. Expand only this review window's maximum tracking size.
            Marshal.WriteInt32(lParam, 32, 4096);
            Marshal.WriteInt32(lParam, 36, 4096);
        }
        return IntPtr.Zero;
    }

    private static async Task SetViewport(Window window, (int Width, int Height) size)
    {
        var content = (FrameworkElement)window.Content;
        var dpi = VisualTreeHelper.GetDpi(content);
        window.Width = size.Width / dpi.DpiScaleX + (window.ActualWidth - content.ActualWidth);
        window.Height = size.Height / dpi.DpiScaleY + (window.ActualHeight - content.ActualHeight);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Assert.InRange(content.ActualWidth * dpi.DpiScaleX, size.Width - 1, size.Width + 1);
        Assert.InRange(content.ActualHeight * dpi.DpiScaleY, size.Height - 1, size.Height + 1);
    }

    private static async Task CaptureResolutionMatrix(Window window, ShellViewModel model)
    {
        foreach (var size in ReviewSizes)
        {
            await SetViewport(window, size);
            foreach (var page in new[] { "Dashboard", "Products", "Point of sale" })
            {
                var command = model.Navigation.SelectMany(group => group.Items).Single(item => item.Key == page).Command;
                await InvokeAutomationButton(window, command);
                Assert.Equal("Ready", model.Status);
                if (page == "Dashboard")
                    await Task.Delay(150);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var file = page.ToLowerInvariant().Replace(' ', '-');
                Capture(window, $"matrix/{size.Width}x{size.Height}/{file}-light.png");
                await InvokeAutomationButton(window, model.ToggleThemeCommand);
                if (page == "Dashboard")
                    await Task.Delay(150);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Capture(window, $"matrix/{size.Width}x{size.Height}/{file}-dark.png");
                await InvokeAutomationButton(window, model.ToggleThemeCommand);
            }
        }
        await SetViewport(window, (911, 512));
        Assert.False(model.Sidebar);
        var scanner = Assert.IsType<System.Windows.Controls.TextBox>(window.FindName("ScannerInput"));
        var cart = Assert.IsType<System.Windows.Controls.DataGrid>(window.FindName("CartGrid"));
        Capture(window, "matrix/compact/point-of-sale-light.png");
        Assert.True(scanner.IsVisible && scanner.ActualWidth > 220);
        Assert.True(cart.IsVisible && cart.ActualHeight >= cart.ColumnHeaderHeight + 2 * cart.RowHeight,
            $"Compact cart height was {cart.ActualHeight:0.#}.");
        await SetViewport(window, ReviewSizes[0]);
    }

    private static async Task CaptureNativeDialogs(Window owner)
    {
        var confirmation = new FormsWindow("Point of sale", "Cancel this sale?", [], "Confirm", confirm: true) { Owner = owner };
        confirmation.Show();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Assert.Contains(VisualChildren<System.Windows.Controls.Button>(confirmation), button => button.IsDefault && button.IsCancel);
        Capture(confirmation, "dialogs/confirmation.png");
        confirmation.Close();

        var form = new FormsWindow("Edit cart", "Compact Keyboard 002 · 40 Available",
            [FormField.Entry("Quantity", 1m), FormField.Entry("Discount", 0m)]) { Owner = owner };
        form.Show();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var quantity = VisualChildren<System.Windows.Controls.TextBox>(form).First();
        quantity.Text = "invalid";
        var accept = VisualChildren<System.Windows.Controls.Button>(form).Single(button => button.IsDefault);
        accept.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        Assert.Contains(VisualChildren<System.Windows.Controls.TextBlock>(form), text => text.Text.Contains("Enter a valid number."));
        Assert.True(form.IsVisible);
        Capture(form, "dialogs/validation.png");
        form.Close();
    }
}
