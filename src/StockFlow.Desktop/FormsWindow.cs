using System.Collections;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Data;
using StockFlow.Domain;

namespace StockFlow.Desktop;

public sealed class FormField
{
    public string Label { get; init; } = "";
    public string Text { get; set; } = "";
    public object? Selected { get; set; }
    public IEnumerable? Choices { get; init; }
    public bool IsSecret { get; init; }
    public bool ReadOnly { get; init; }
    public bool Numeric { get; init; }

    public static FormField Entry(string label, object? value = null, bool readOnly = false) =>
        new() { Label = label, Text = Convert.ToString(value, Localizer.Culture) ?? "", ReadOnly = readOnly, Numeric = value is decimal or int };
    public static FormField Pick(string label, IEnumerable choices, object? selected = null) =>
        new() { Label = label, Choices = choices, Selected = selected };
    public static FormField Number(string label) => new() { Label = label, Numeric = true };
    public static FormField Secret(string label) => new() { Label = label, IsSecret = true };

    public decimal Decimal() => decimal.TryParse(Text.Trim(), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, Localizer.Culture, out var amount)
        ? amount : throw new BusinessRuleException($"{Localizer.T(Label)} · {Localizer.T("Enter a valid number.")}");
    public T Value<T>() => Selected is T value ? value :
        throw new BusinessRuleException($"{Localizer.T(Label)} · {Localizer.T("Select a value.")}");
}

public sealed class FormsWindow : Window
{
    public IReadOnlyList<FormField> Fields { get; }

    public FormsWindow(string title, string description, IReadOnlyList<FormField> fields, string? acceptLabel = null,
        bool confirm = false, Action<IReadOnlyList<FormField>>? validate = null)
    {
        Fields = fields;
        Title = title;
        Width = 510;
        MinWidth = 350;
        MaxHeight = Math.Max(320, SystemParameters.WorkArea.Height - 32);
        SizeToContent = SizeToContent.Height;
        ResizeMode = fields.Count > 0 ? ResizeMode.CanResizeWithGrip : ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        UseLayoutRounding = true;
        SetResourceReference(BackgroundProperty, "Surface");
        SetResourceReference(ForegroundProperty, "Ink");
        FontSize = 14;

        var layout = new DockPanel { Margin = new Thickness(26), LastChildFill = true };
        var header = new StackPanel { Margin = new Thickness(0, 0, 0, 18) };
        header.Children.Add(new TextBlock { Text = title, FontSize = 24, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        if (description.Length > 0)
        {
            var summary = new TextBlock { Text = description, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 7, 0, 0) };
            summary.SetResourceReference(ForegroundProperty, "Muted");
            header.Children.Add(summary);
        }
        DockPanel.SetDock(header, Dock.Top);
        layout.Children.Add(header);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        var cancel = new Button { Content = Localizer.T("Cancel"), IsCancel = true, IsDefault = confirm };
        var accept = new Button { Content = Localizer.T(acceptLabel ?? "Continue"), IsDefault = !confirm, Margin = new Thickness(0) };
        accept.SetResourceReference(StyleProperty, "Primary");
        var error = new TextBlock { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 6, 0, 0) };
        error.SetResourceReference(StyleProperty, "ErrorText");
        var readOnly = !confirm && fields.All(x => x.ReadOnly);
        var editors = new Dictionary<FormField, FrameworkElement>();
        ListBox? virtualizedForm = null;
        if (readOnly)
            accept.Content = Localizer.T("Close");
        accept.Click += (_, _) =>
        {
            FormField? invalid = null;
            try
            {
                foreach (var field in Fields.Where(x => !x.ReadOnly))
                {
                    invalid = field;
                    if (field.Numeric)
                        _ = field.Decimal();
                    if (field.Choices is not null && field.Selected is null)
                        throw new BusinessRuleException($"{Localizer.T(field.Label)} · {Localizer.T("Select a value.")}");
                }
                invalid = null;
                validate?.Invoke(Fields);
                DialogResult = true;
            }
            catch (BusinessRuleException failure)
            {
                error.Text = failure.Message;
                error.Visibility = Visibility.Visible;
                UIElementAutomationPeer.CreatePeerForElement(error)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
                if (invalid is not null && editors.TryGetValue(invalid, out var editor))
                {
                    editor.BringIntoView();
                    editor.Focus();
                    if (editor is TextBox box)
                        box.SelectAll();
                }
                else if (invalid is not null)
                    virtualizedForm?.ScrollIntoView(invalid);
            }
        };
        if (!readOnly)
            buttons.Children.Add(cancel);
        buttons.Children.Add(accept);
        header.Children.Add(error);
        DockPanel.SetDock(buttons, Dock.Bottom);
        layout.Children.Add(buttons);

        var maxFormHeight = Math.Max(160, MaxHeight - 200);
        if (fields.Count == 0)
            Loaded += (_, _) => (confirm ? cancel : accept).Focus();
        else if (fields.Count >= 80)
        {
            var view = new ListBox
            {
                ItemsSource = fields,
                MaxHeight = maxFormHeight,
                BorderThickness = new Thickness(0),
                Background = System.Windows.Media.Brushes.Transparent,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                IsTabStop = false
            };
            virtualizedForm = view;
            view.SetValue(VirtualizingPanel.IsVirtualizingProperty, true);
            view.SetValue(ScrollViewer.CanContentScrollProperty, true);
            var template = new DataTemplate { VisualTree = new FrameworkElementFactory(typeof(FieldEditor)) };
            template.VisualTree.SetBinding(FieldEditor.FieldProperty, new Binding());
            view.ItemTemplate = template;
            layout.Children.Add(view);
        }
        else
        {
            var form = new StackPanel();
            FrameworkElement? first = null;
            foreach (var field in fields)
            {
                var element = FieldEditor.Build(field, out var editor);
                editors[field] = editor;
                if (!field.ReadOnly)
                    first ??= editor;
                form.Children.Add(element);
            }
            layout.Children.Add(new ScrollViewer
            {
                Content = form,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                MaxHeight = maxFormHeight
            });
            Loaded += (_, _) =>
            {
                (first ?? accept).Focus();
                if (first is TextBox text && fields.First(x => !x.ReadOnly).Numeric)
                    text.SelectAll();
            };
        }
        var surface = new Border { Child = layout };
        surface.SetResourceReference(Border.BackgroundProperty, "Surface");
        Content = surface;
    }
}

public sealed class FieldEditor : ContentControl
{
    public static readonly DependencyProperty FieldProperty = DependencyProperty.Register(
        "Field", typeof(FormField), typeof(FieldEditor), new PropertyMetadata(null, (owner, args) =>
        {
            var control = (FieldEditor)owner;
            control.Content = args.NewValue is FormField field ? Build(field, out _) : null;
        }));

    internal static FrameworkElement Build(FormField field, out FrameworkElement editor)
    {
        if (field.IsSecret)
        {
            var box = new PasswordBox();
            box.PasswordChanged += (_, _) => field.Text = box.Password;
            editor = box;
        }
        else if (field.Choices is not null)
        {
            var box = new ComboBox { ItemsSource = field.Choices, SelectedItem = field.Selected };
            box.SelectionChanged += (_, _) => field.Selected = box.SelectedItem;
            editor = box;
        }
        else
        {
            var box = new TextBox { Text = field.Text, IsReadOnly = field.ReadOnly };
            if (field.ReadOnly)
            {
                box.TextWrapping = TextWrapping.Wrap;
                box.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
                box.MaxHeight = 132;
            }
            box.TextChanged += (_, _) => field.Text = box.Text;
            editor = box;
        }

        var label = new Label { Content = Localizer.T(field.Label), Target = editor, Padding = new Thickness(0, 7, 0, 3) };
        AutomationProperties.SetLabeledBy(editor, label);
        label.SetResourceReference(ForegroundProperty, "Ink");
        var panel = new StackPanel();
        panel.Children.Add(label);
        panel.Children.Add(editor);
        return panel;
    }
}
