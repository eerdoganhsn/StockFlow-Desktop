using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using StockFlow.Application;
using StockFlow.Desktop;
using StockFlow.Domain;
using StockFlow.Infrastructure;
using Xunit;

namespace StockFlow.UnitTests;

public sealed partial class WpfSmokeTests
{
    private static async Task ExerciseAuditWorkflow(Window window, ShellViewModel model, AuditDialogs dialogs, string password)
    {
        const string sku = "AUDIT-001";
        const string barcode = "SFAUDIT100";
        var allRoutes = model.Navigation.SelectMany(group => group.Items).Select(item => item.Key).ToArray();
        Assert.Equal(31, allRoutes.Length);
        foreach (var key in allRoutes)
        {
            await Open(key);
            if (key == "Settings")
            {
                Assert.True(model.IsSettings);
                Assert.NotEmpty(model.SettingsSections);
            }
            else if (key != "Dashboard")
            {
                Assert.True(model.IsGrid, key);
                Assert.NotEmpty(model.Headers);
            }
            Capture(window, $"screens/{key.ToLowerInvariant().Replace(' ', '-')}.png");
        }
        await model.ShowNotificationsCommand.ExecuteAsync(null);
        Assert.Equal("Notifications", model.Title);
        Ready("Notifications");
        Capture(window, "screens/notifications.png");
        var pending = Choose<NotificationRow>(row => row.Kind == "PurchaseReceipt");
        await Action("Open related module");
        Assert.Equal(pending.ReferenceId, Assert.IsType<TradeOrder>(Assert.Single(model.Rows).Item).Id);
        await model.ShowNotificationsCommand.ExecuteAsync(null);
        Ready("Notifications after following a link");
        await Action("Mark all read");
        Assert.Contains("0", model.NotificationLabel);

        await Open("Products");
        dialogs.EditNext("New product", fields =>
        {
            fields[0].Text = "AUDIT-P";
            fields[1].Text = sku;
            fields[2].Text = barcode;
            fields[3].Text = "Audit test product";
            fields[8].Text = "10";
            fields[9].Text = "20";
            fields[10].Text = "20";
        });
        await Action("New");
        model.SearchText = sku;
        await model.SearchAllCommand.ExecuteAsync(null);
        Ready("Global search");
        Assert.Equal("Search results", model.Title);
        Assert.Equal(sku, Choose<SearchResult>(row => row.Module == "Products").SearchText);
        Capture(window, "screens/search-results.png");
        await Action("Open");
        Ready("Search result target");
        Assert.Equal(sku, Assert.Single(model.Rows).Cells[0]);

        await Open("Purchase orders");
        dialogs.EditNext("New order", fields =>
        {
            Select(fields[0], "Example Supply 01");
            Select(fields[1], "Central Distribution");
        });
        dialogs.EditNext("Add line", fields => { Select(fields[0], sku); fields[1].Text = "100"; });
        await Action("New");
        var incoming = Choose<TradeOrder>(x => x.Status == OrderStatus.Draft);
        await Action("Send order");
        Choose<TradeOrder>(x => x.Id == incoming.Id);
        dialogs.EditNext("Receive", fields => fields[0].Text = "100");
        await Action("Receive");
        Assert.Equal(OrderStatus.Completed, Choose<TradeOrder>(x => x.Id == incoming.Id).Status);

        await Open("Transfers");
        dialogs.EditNext("Transfers", fields =>
        {
            Select(fields[0], "Central Distribution");
            Select(fields[1], "North Depot");
        });
        dialogs.EditNext("Add line", fields => { Select(fields[0], sku); fields[1].Text = "30"; });
        await Action("New");
        var transfer = Choose<Transfer>(x => x.Status == TransferStatus.Draft);
        await Action("Approve");
        Choose<Transfer>(x => x.Id == transfer.Id);
        await Action("Dispatch");
        Choose<Transfer>(x => x.Id == transfer.Id);
        await Action("Receive");
        Assert.Equal(TransferStatus.Completed, Choose<Transfer>(x => x.Id == transfer.Id).Status);

        await Open("Point of sale");
        dialogs.EditNext("Find customer", fields => fields[0].Text = "CUS-001");
        dialogs.EditNext("Find customer", fields => Assert.EndsWith("CUS-001", fields[0].Value<Choice>().Name));
        await InvokeAutomationButton(window, model.FindPosCustomerCommand);
        Ready("Find POS customer");
        dialogs.AssertConsumed();
        Assert.Equal("Sample Retail 01", model.PosCustomer?.Name);
        await InvokeAutomationButton(window, model.HoldCartCommand);
        Ready("Hold scanned demo cart");
        Assert.Empty(model.Cart);
        model.PosWarehouse = model.PosWarehouses.Single(x => x.Name == "North Depot");
        model.SearchText = barcode;
        await model.ScanCommand.ExecuteAsync(null);
        Ready("Scan audit product");
        model.CartSelection = Assert.Single(model.Cart);
        dialogs.EditNext("Edit cart", fields => fields[0].Text = "5");
        await model.EditCartCommand.ExecuteAsync(null);
        Ready("Edit POS quantity");

        var files = Directory.CreateTempSubdirectory("StockFlow-wpf-audit-");
        try
        {
            var receipt = Path.Combine(files.FullName, "receipt.pdf");
            dialogs.NextFile = receipt;
            dialogs.EditNext("Complete sale", fields =>
            {
                Assert.Equal(120m, fields[1].Decimal());
                fields[1].Text = "50";
            });
            await InvokeAutomationButton(window, model.CompleteCartCommand);
            Ready("POS sale and receipt");
            Assert.StartsWith("%PDF", System.Text.Encoding.ASCII.GetString(await File.ReadAllBytesAsync(receipt)));
            Assert.Empty(model.Cart);

            await Open("Sales returns");
            var order = Choose<TradeOrder>(x => x.Status == OrderStatus.Completed);
            dialogs.EditNext("Return", fields => fields[1].Text = "Audit return");
            dialogs.EditNext("Return quantities", fields => fields[0].Text = "2");
            await Action("Return");
            Assert.Equal(OrderStatus.PartiallyReturned, Choose<TradeOrder>(x => x.Id == order.Id).Status);

            await Open("Stock overview");
            model.SearchText = sku;
            await model.RefreshCommand.ExecuteAsync(null);
            Ready("Stock verification");
            var balances = model.Rows.Select(row => Assert.IsType<StockRow>(row.Item)).ToDictionary(x => x.Warehouse, x => x.OnHand);
            Assert.Equal(70m, balances["Central Distribution"]);
            Assert.Equal(27m, balances["North Depot"]);

            await Open("Stocktaking");
            dialogs.EditNext("Start stock count", fields => Select(fields[0], "North Depot"));
            await Action("Start");
            var count = Choose<StockCount>(x => x.Status == CountStatus.InProgress);
            dialogs.EditNext("Submit count", fields =>
            {
                foreach (var entry in fields)
                {
                    var expected = entry.Label.Split(' ').Last();
                    Assert.True(decimal.TryParse(expected, CultureInfo.CurrentCulture, out _), entry.Label);
                    entry.Text = expected;
                }
            });
            await Action("Submit");
            Choose<StockCount>(x => x.Id == count.Id);
            dialogs.EditNext("Approve count", _ => { });
            await Action("Approve");
            Assert.Equal(CountStatus.Completed, Choose<StockCount>(x => x.Id == count.Id).Status);

            await Open("Sales report");
            var sales = Path.Combine(files.FullName, "sales.xlsx");
            dialogs.NextFile = sales;
            await Action("Export");
            Assert.True(File.Exists(sales));

            await Open("Inventory report");
            var inventory = Path.Combine(files.FullName, "inventory.xlsx");
            dialogs.NextFile = inventory;
            await Action("Export");
            Assert.True(File.Exists(inventory));
            await Open("Audit log");
            Assert.Contains(model.Rows, row => row.Item is AuditRow { Action: "Order.Return" });
        }
        finally { files.Delete(recursive: true); }

        var largeForm = new FormsWindow("Audit large-count layout", "",
            Enumerable.Range(1, 1000).Select(row => FormField.Number($"Counted {row}")).ToArray())
        {
            Owner = System.Windows.Application.Current.MainWindow,
            ShowInTaskbar = false
        };
        largeForm.Show();
        try
        {
            largeForm.UpdateLayout();
            var list = Assert.Single(VisualChildren<System.Windows.Controls.ListBox>(largeForm));
            Assert.NotNull(list.ItemContainerGenerator.ContainerFromIndex(0));
            Assert.Null(list.ItemContainerGenerator.ContainerFromIndex(999));
        }
        finally { largeForm.Close(); }

        model.SignOutCommand.Execute(null);
        Assert.Empty(model.Rows);
        Assert.Empty(model.Actions);
        Assert.Empty(model.Navigation);
        model.IdentityText = "viewer@stockflow.local";
        await model.SignInCommand.ExecuteAsync(password);
        Ready("Viewer login following administrator logout");
        Assert.DoesNotContain(model.Navigation.SelectMany(g => g.Items), item => item.Key == "Sales report");
        Assert.DoesNotContain(model.Metrics, item => item.Label == "Receivables");

        async Task Open(string key)
        {
            var item = model.Navigation.SelectMany(g => g.Items).Single(item => item.Key == key);
            await InvokeAutomationButton(window, item.Command);
            Ready(key);
            Assert.Equal(item.Label, model.Title);
        }

        async Task Action(string label)
        {
            var command = model.Actions.Single(x => x.Label == label);
            await InvokeAutomationButton(window, command.Command);
            Ready($"{model.Title}: {label}");
            dialogs.AssertConsumed();
        }

        T Choose<T>(Func<T, bool> match)
        {
            model.SelectedRow = model.Rows.First(row => row.Item is T item && match(item));
            return (T)model.SelectedRow.Item;
        }

        void Ready(string stage) => Assert.True(model.Status == "Ready", $"{stage}: {model.Status}");

        static void Select(FormField field, string name) =>
            field.Selected = field.Choices!.Cast<Choice>().Single(choice => choice.Name == name || choice.Name.StartsWith(name + " · "));
    }

    private static async Task InvokeAutomationButton(Window window, ICommand command)
    {
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        window.UpdateLayout();
        var button = Assert.Single(VisualChildren<Button>(window), b => b.IsVisible && ReferenceEquals(b.Command, command));
        Assert.True(button.IsEnabled);
        var peer = new ButtonAutomationPeer(button);
        var invoke = Assert.IsAssignableFrom<IInvokeProvider>(peer.GetPattern(PatternInterface.Invoke));
        var before = (command as IAsyncRelayCommand)?.ExecutionTask;
        invoke.Invoke();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        if (command is IAsyncRelayCommand asyncCommand)
        {
            var execution = asyncCommand.ExecutionTask;
            Assert.NotNull(execution);
            Assert.NotSame(before, execution);
            await execution;
        }
    }

    private static IEnumerable<T> VisualChildren<T>(System.Windows.DependencyObject parent) where T : System.Windows.DependencyObject
    {
        for (var index = 0; index < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, index);
            if (child is T match)
                yield return match;
            foreach (var descendant in VisualChildren<T>(child))
                yield return descendant;
        }
    }

    private sealed class AuditDialogs : IWorkspaceDialogs
    {
        private readonly Queue<(string Title, Action<IReadOnlyList<FormField>> Edit)> _edits = new();
        public string? NextFile { get; set; }

        public void EditNext(string title, Action<IReadOnlyList<FormField>> edit) => _edits.Enqueue((title, edit));

        public IReadOnlyList<FormField>? Edit(string title, string description, IReadOnlyList<FormField> fields)
        {
            var edit = _edits.Dequeue();
            Assert.Equal(edit.Title, title);
            edit.Edit(fields);
            return fields;
        }

        public bool Confirm(string title, string message) =>
            message != "Add another line?" && message != "Open the saved PDF?";

        public string? Save(SaveFileDialog dialog)
        {
            var path = NextFile;
            NextFile = null;
            return path;
        }

        public void AssertConsumed() => Assert.Empty(_edits);
    }
}
