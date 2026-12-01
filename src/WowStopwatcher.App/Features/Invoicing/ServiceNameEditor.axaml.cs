using Avalonia.Controls;
using Avalonia.Interactivity;

namespace WowStopwatcher.App.Features.Invoicing;

/// <summary>Edits one <see cref="ServiceNameFieldViewModel"/>: a Static/Script switch, the text box or the script button, and the result.</summary>
public partial class ServiceNameEditor : UserControl
{
    public ServiceNameEditor() => InitializeComponent();

    private void OnEditScriptClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ServiceNameFieldViewModel field)
        {
            return;
        }

        var dialog = new ScriptEditorDialog();
        dialog.DataContext = field.CreateScriptEditor(dialog.Close);
        if (TopLevel.GetTopLevel(this) is Window owner)
        {
            _ = dialog.ShowDialog(owner);
        }
        else
        {
            dialog.Show();
        }
    }
}
