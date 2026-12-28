using System;
using System.Collections.Generic;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using DualView.GUI.ViewModels;

namespace DualView.GUI.Views;

public partial class CollectionSplitWindow : Window
{
    private readonly HashSet<Key> heldKeys = new();

    public CollectionSplitWindow()
    {
        InitializeComponent();

        Opened += (_, _) => ColumnsArea.Focus();

        // Tunnel so that focused buttons don't use up the arrow keys
        AddHandler(KeyDownEvent, OnNavigationKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, (_, e) => heldKeys.Remove(e.Key), RoutingStrategies.Tunnel, true);

        // Key releases are not received while another window is active
        Deactivated += (_, _) => heldKeys.Clear();

        DataContextChanged += (_, _) =>
        {
            if (DataContext is CollectionSplitWindowViewModel viewModel)
            {
                viewModel.CloseRequested += (_, _) => Close();
                viewModel.PropertyChanged += OnViewModelPropertyChanged;
            }
        };
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        // Don't block the entire application (or computer) from shutting down
        if (e.CloseReason is not (WindowCloseReason.ApplicationShutdown or WindowCloseReason.OSShutdown) &&
            DataContext is CollectionSplitWindowViewModel { HasPendingMoves: true } viewModel)
        {
            e.Cancel = true;
            _ = viewModel.ConfirmCloseAsync();
            return;
        }

        base.OnClosing(e);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(CollectionSplitWindowViewModel.IsPickerOpen) ||
            sender is not CollectionSplitWindowViewModel viewModel)
            return;

        // Wait for the visibility change to apply as hidden controls can't be focused
        Dispatcher.UIThread.Post(() =>
        {
            if (viewModel.IsPickerOpen)
            {
                PickerNameInput.Focus();
            }
            else
            {
                ColumnsArea.Focus();
            }
        }, DispatcherPriority.Loaded);
    }

    private void OnNavigationKeyDown(object? sender, KeyEventArgs e)
    {
        // The picker needs the keys for typing
        if (e.KeyModifiers != KeyModifiers.None ||
            DataContext is not CollectionSplitWindowViewModel { IsPickerOpen: false } viewModel)
            return;

        if (e.Key is not (Key.W or Key.Up or Key.S or Key.Down or Key.A or Key.Left or Key.D or Key.Right or
            Key.PageUp or Key.PageDown))
        {
            return;
        }

        e.Handled = true;

        // Key repeats are ignored on purpose. When showing a big image makes the window lag, repeats are generated even
        // for a short press as the key release is noticed late, and there's no way to tell those from a held key.
        if (!heldKeys.Add(e.Key))
            return;

        switch (e.Key)
        {
            case Key.W or Key.Up:
                viewModel.BrowsePrevious();
                break;
            case Key.S or Key.Down:
                viewModel.BrowseNext();
                break;
            case Key.PageUp:
                viewModel.BrowsePageBack();
                break;
            case Key.PageDown:
                viewModel.BrowsePageForward();
                break;
            case Key.A or Key.Left:
                viewModel.MoveLeft();
                break;
            case Key.D or Key.Right:
                viewModel.MoveRight();
                break;
        }
    }

    private void OnPickerKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not CollectionSplitWindowViewModel viewModel)
            return;

        // When the suggestions are open, the input box handles these keys itself before they get here
        if (e.Key == Key.Enter && e.Source is not Button)
        {
            _ = viewModel.AcceptPicker();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            viewModel.CancelPicker();
            e.Handled = true;
        }
    }

    private void OnPickerTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (sender is AutoCompleteBox { SelectedItem: null, Text: var text } &&
            DataContext is CollectionSplitWindowViewModel viewModel)
        {
            _ = viewModel.LoadPickerSuggestionsAsync(text ?? string.Empty);
        }
    }
}
