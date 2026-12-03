using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace WowStopwatcher.App.Features.Invoicing;

public partial class InvoiceDetailsView : UserControl
{
    private InvoiceDetailsViewModel? _viewModel;

    public InvoiceDetailsView()
    {
        InitializeComponent();
        // A note is saved a moment after typing and at once when its box loses focus.
        AddHandler(LostFocusEvent, OnLostFocus, RoutingStrategies.Bubble);
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }

        _viewModel = DataContext as InvoiceDetailsViewModel;
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        }
    }

    // The drift form opens from a day far down the page; scroll the form into view.
    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(InvoiceDetailsViewModel.FormKind) && _viewModel?.IsAddDriftForm == true)
        {
            Dispatcher.UIThread.Post(() => FormBorder.BringIntoView(), DispatcherPriority.Loaded);
        }
    }

    private void OnLostFocus(object? sender, RoutedEventArgs e)
    {
        if (e.Source is TextBox && DataContext is InvoiceDetailsViewModel viewModel)
        {
            viewModel.FlushNotes();
        }
    }
}
