using System.Windows;
using Microsoft.Win32;

namespace StockFlow.Desktop;

public interface IWorkspaceDialogs
{
    IReadOnlyList<FormField>? Edit(string title, string description, IReadOnlyList<FormField> fields);
    IReadOnlyList<FormField>? Edit(string title, string description, IReadOnlyList<FormField> fields, Action<IReadOnlyList<FormField>> validate)
    {
        var result = Edit(title, description, fields);
        if (result is not null)
            validate(result);
        return result;
    }
    bool Confirm(string title, string message);
    string? Save(SaveFileDialog dialog);
}

internal sealed class WorkspaceDialogs : IWorkspaceDialogs
{
    private static Window? Owner => System.Windows.Application.Current.MainWindow;

    public IReadOnlyList<FormField>? Edit(string title, string description, IReadOnlyList<FormField> fields)
    {
        var dialog = new FormsWindow(title, description, fields) { Owner = Owner };
        return dialog.ShowDialog() == true ? fields : null;
    }

    public IReadOnlyList<FormField>? Edit(string title, string description, IReadOnlyList<FormField> fields,
        Action<IReadOnlyList<FormField>> validate)
    {
        var dialog = new FormsWindow(title, description, fields, validate: validate) { Owner = Owner };
        return dialog.ShowDialog() == true ? fields : null;
    }

    public bool Confirm(string title, string message)
    {
        var dialog = new FormsWindow(title, message, [], "Confirm", confirm: true) { Owner = Owner };
        return dialog.ShowDialog() == true;
    }

    public string? Save(SaveFileDialog dialog) => dialog.ShowDialog(Owner) == true ? dialog.FileName : null;
}
