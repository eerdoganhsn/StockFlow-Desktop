using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace StockFlow.Desktop;

public partial class MainWindow : Window
{
    private readonly ShellViewModel _model;
    private readonly DispatcherTimer _idleTimer = new() { Interval = TimeSpan.FromSeconds(15) };
    private static readonly CellFormatter Formatter = new();
    private bool? _compact;
    private readonly Queue<string> _scans = new();
    private bool _processingScans;

    public MainWindow(ShellViewModel model)
    {
        InitializeComponent();
        _model = model;
        DataContext = model;
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        model.PropertyChanged += OnModelChanged;
        Loaded += (_, _) => IdentityInput.Focus();
        SizeChanged += (_, _) => UpdateWindowLayout();
        Workspace.SizeChanged += (_, _) => UpdateWorkspaceLayout();
        RefreshButton.SizeChanged += (_, _) => UpdateWorkspaceLayout();
        _idleTimer.Tick += CheckIdle;
        _idleTimer.Start();
        Closed += (_, _) =>
        {
            _idleTimer.Stop();
            _idleTimer.Tick -= CheckIdle;
            model.PropertyChanged -= OnModelChanged;
        };
    }

    private void UpdateWindowLayout()
    {
        var compact = ActualWidth < 1040;
        if (_compact == compact)
            return;
        _compact = compact;
        _model.Sidebar = !compact;
        SidebarPanel.Width = compact ? 168 : 202;
        CheckoutPanel.Width = compact ? 278 : 340;
        CartQuantityColumn.Width = compact ? 52 : 64;
        CartTotalColumn.Width = compact ? 78 : 90;
        Workspace.Margin = compact ? new Thickness(12, 9, 12, 8) : new Thickness(20, 14, 20, 12);
        CompanyText.MaxWidth = compact ? 95 : 150;
        NotificationText.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
    }

    private void UpdateWorkspaceLayout()
    {
        DashboardMetrics.Tag = Workspace.ActualWidth < 580 ? 2 : Workspace.ActualWidth < 810 ? 3 : 4;
        var inlineActions = _model.IsPos && Workspace.ActualHeight < 550 && Workspace.ActualWidth >= 610;
        Grid.SetRow(PageActions, inlineActions ? 0 : 1);
        PageActions.HorizontalAlignment = inlineActions ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;
        PageActions.VerticalAlignment = inlineActions ? VerticalAlignment.Bottom : VerticalAlignment.Stretch;
        PageActions.Margin = new Thickness(0, 0, inlineActions ? RefreshButton.ActualWidth + 18 : 0, 5);
    }

    private void CheckIdle(object? sender, EventArgs args) => _model.CheckIdle();

    private async void SignInClick(object sender, RoutedEventArgs e)
    {
        if (!_model.SignInCommand.CanExecute(null))
            return;
        var password = PasswordInput.Password;
        PasswordInput.Clear();
        await _model.SignInCommand.ExecuteAsync(password);
        if (!_model.SignedIn)
            PasswordInput.Focus();
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ShellViewModel.SignedIn))
        {
            LoginPanel.Visibility = _model.SignedIn ? Visibility.Collapsed : Visibility.Visible;
            if (!_model.SignedIn)
                IdentityInput.Focus();
        }
        else if (e.PropertyName == nameof(ShellViewModel.Busy))
            SignInButton.IsEnabled = !_model.Busy;
        else if (e.PropertyName == nameof(ShellViewModel.LanguageLabel))
        {
            CartProductColumn.Header = _model.L("Product");
            CartQuantityColumn.Header = _model.L("Qty");
            CartTotalColumn.Header = _model.L("Total");
        }
        else if (e.PropertyName == nameof(ShellViewModel.IsPos))
        {
            UpdateWorkspaceLayout();
            ScannerInput.Clear();
            _scans.Clear();
            if (_model.IsPos)
                Dispatcher.InvokeAsync(() => ScannerInput.Focus(), DispatcherPriority.Input);
        }
        else if (e.PropertyName == nameof(ShellViewModel.Title) && _model.Sidebar)
        {
            Dispatcher.InvokeAsync(ShowSelectedNavigation, DispatcherPriority.Loaded);
        }
        else if (e.PropertyName == nameof(ShellViewModel.Status))
        {
            var status = _model.SignedIn ? WorkspaceStatus : LoginStatus;
            if (UIElementAutomationPeer.CreatePeerForElement(status) is { } peer)
                peer.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
        else if (e.PropertyName == nameof(ShellViewModel.Headers))
        {
            RecordsGrid.Columns.Clear();
            for (var i = 0; i < _model.Headers.Length; i++)
            {
                var header = _model.Headers[i];
                var numeric = new[] { "Price", "Purchase price", "Selling price", "Qty", "Quantity", "Available", "On hand",
                    "Reserved", "Total", "Amount", "Balance", "Net", "Tax", "Discount", "Cost" }.Any(x => _model.L(x) == header);
                RecordsGrid.Columns.Add(new DataGridTextColumn
                {
                    Header = header,
                    Binding = new Binding($"Cells[{i}]") { Converter = Formatter },
                    SortMemberPath = $"Cells[{i}]",
                    ElementStyle = (Style)FindResource(numeric ? "TableNumber" : "TableText"),
                    HeaderStyle = (Style)FindResource(numeric ? "TableNumberHeader" : typeof(DataGridColumnHeader)),
                    Width = new DataGridLength(header == _model.L("Message") ? 3 : i == 1 ? 1.65 : 1, DataGridLengthUnitType.Star),
                    MinWidth = Math.Clamp(header.Length * 7 + 32, 82, 172)
                });
            }
        }
    }

    private void ShowSelectedNavigation()
    {
        if (!NavigationScroll.IsVisible)
            return;
        var selected = _model.Navigation.SelectMany(group => group.Items).FirstOrDefault(item => item.Selected);
        if (selected is not null)
            FindButton(NavigationScroll, selected.Command)?.BringIntoView();

        static Button? FindButton(DependencyObject parent, ICommand command)
        {
            if (parent is Button button && ReferenceEquals(button.Command, command))
                return button;
            for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
            {
                if (FindButton(VisualTreeHelper.GetChild(parent, index), command) is { } match)
                    return match;
            }
            return null;
        }
    }

    private async void ScannerKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Down && _model.Rows.Count > 0)
        {
            RecordsGrid.SelectedIndex = 0;
            RecordsGrid.CurrentCell = new DataGridCellInfo(RecordsGrid.SelectedItem, RecordsGrid.Columns[0]);
            RecordsGrid.ScrollIntoView(RecordsGrid.SelectedItem);
            RecordsGrid.Focus();
            e.Handled = true;
            return;
        }
        if (e.Key != Key.Enter)
            return;
        e.Handled = true;
        var input = ScannerInput.Text.Trim();
        if (input.Length == 0 || !_processingScans && !_model.ScanCommand.CanExecute(input))
            return;
        ScannerInput.Clear();
        _scans.Enqueue(input);
        if (_processingScans)
            return;

        _processingScans = true;
        try
        {
            while (_model.IsPos && _scans.TryDequeue(out var barcode))
            {
                await _model.ScanCommand.ExecuteAsync(barcode);
                if (_model.StatusError && _scans.Count == 0 && ScannerInput.Text.Length == 0 && _model.IsPos)
                {
                    ScannerInput.Text = barcode;
                    ScannerInput.SelectAll();
                }
            }
        }
        finally { _processingScans = false; }
    }

    private void SearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;
        e.Handled = true;
        if (_model.IsPos && !Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
            Run(_model.ScanCommand);
        else
            Run(_model.SearchAllCommand);
    }

    private void OnShortcut(object sender, KeyEventArgs e)
    {
        if (!_model.SignedIn)
            return;
        switch (e.Key)
        {
            case Key.F when Keyboard.Modifiers == ModifierKeys.Control:
                GlobalSearch.Focus();
                GlobalSearch.SelectAll();
                break;
            case Key.F2:
                var input = _model.IsPos ? ScannerInput : GlobalSearch;
                input.Focus();
                input.SelectAll();
                break;
            case Key.F4 when _model.IsPos && CustomerChooser.IsEnabled:
                Run(_model.FindPosCustomerCommand);
                break;
            case Key.F8 when _model.IsPos && _model.CanProcessCart && !e.IsRepeat:
                Run(_model.HoldCartCommand);
                break;
            case Key.F9 or Key.F10 when _model.IsPos && _model.CanProcessCart && !e.IsRepeat:
                Run(_model.CompleteCartCommand);
                break;
            case Key.Enter when _model.IsPos && RecordsGrid.IsKeyboardFocusWithin && _model.CanAddCart && !e.IsRepeat:
                Run(_model.AddCartCommand);
                break;
            case Key.Enter when _model.IsPos && CartGrid.IsKeyboardFocusWithin && _model.CanEditCart && !e.IsRepeat:
                Run(_model.EditCartCommand);
                break;
            case Key.Delete when _model.IsPos && CartGrid.IsKeyboardFocusWithin && _model.CanEditCart && !e.IsRepeat:
                Run(_model.RemoveCartCommand);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private void WarehouseChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DataContext is ShellViewModel model)
            Run(model.PosWarehouseChangedCommand);
    }

    private void RecordsDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_model.IsPos && _model.CanAddCart && e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(RecordsGrid, source) is DataGridRow)
            Run(_model.AddCartCommand);
    }

    private void CartDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_model.CanEditCart && e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(CartGrid, source) is DataGridRow)
            Run(_model.EditCartCommand);
    }

    private static void Run(ICommand command)
    {
        if (command.CanExecute(null))
            command.Execute(null);
    }

    private sealed class CellFormatter : IValueConverter
    {
        public object Convert(object? value, Type targetType, object parameter, CultureInfo culture) => value switch
        {
            null => "",
            DateTime date => date.ToString("g", Localizer.Culture),
            decimal amount => amount.ToString("0.####", Localizer.Culture),
            bool flag => Localizer.T(flag ? "Yes" : "No"),
            Enum tag => Localizer.T(tag.ToString()),
            _ => value.ToString() ?? ""
        };

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
    }
}
