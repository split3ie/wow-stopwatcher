using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WowStopwatcher.App.Shell;
using WowStopwatcher.Core.Localization;

namespace WowStopwatcher.App.ViewModels;

/// <summary>State of the in-window confirmation dialog (hosted by the main window, shared by pages).</summary>
public sealed partial class ConfirmDialogViewModel : ObservableObject, IDialogService
{
    private Action? _onConfirm;
    private Action? _onSecondary;

    [ObservableProperty]
    private bool _isOpen;

    [ObservableProperty]
    private string _title = string.Empty;

    [ObservableProperty]
    private string _body = string.Empty;

    [ObservableProperty]
    private string _confirmLabel = Loc.T("common.confirm");

    [ObservableProperty]
    private string _secondaryLabel = string.Empty;

    [ObservableProperty]
    private bool _hasSecondary;

    /// <summary>Opens the dialog; <paramref name="onConfirm"/> runs only if the user confirms.</summary>
    public void Show(string title, string body, string confirmLabel, Action onConfirm)
    {
        Title = title;
        Body = body;
        ConfirmLabel = confirmLabel;
        _onConfirm = onConfirm;
        _onSecondary = null;
        HasSecondary = false;
        IsOpen = true;
    }

    /// <summary>Opens the dialog with a second choice; cancelling runs neither action.</summary>
    public void ShowChoice(string title, string body, string confirmLabel, Action onConfirm, string secondaryLabel, Action onSecondary)
    {
        Show(title, body, confirmLabel, onConfirm);
        SecondaryLabel = secondaryLabel;
        _onSecondary = onSecondary;
        HasSecondary = true;
    }

    /// <summary>Closes the dialog without confirming.</summary>
    [RelayCommand]
    public void Cancel()
    {
        _onConfirm = null;
        _onSecondary = null;
        IsOpen = false;
    }

    [RelayCommand]
    private void ConfirmSecondary()
    {
        var action = _onSecondary;
        Cancel();
        action?.Invoke();
    }

    [RelayCommand]
    private void Confirm()
    {
        var action = _onConfirm;
        Cancel();
        action?.Invoke();
    }
}
