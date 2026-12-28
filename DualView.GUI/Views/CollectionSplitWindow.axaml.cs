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

        if (e.Key is not (Key.W or Key.Up or Key.S or Key.Down or Key.A or Key.Left or Key.D or Key.Right))
            return;

        e.Handled = true;

        if (!heldKeys.Add(e.Key))
        {
            OnNavigationKeyRepeat(e.Key, viewModel);
            return;
        }

        switch (e.Key)
        {
            case Key.W or Key.Up:
                viewModel.BrowsePrevious();
                break;
            case Key.S or Key.Down:
                viewModel.BrowseNext();
                break;
            case Key.A or Key.Left:
                viewModel.MoveLeft();
                break;
            case Key.D or Key.Right:
                viewModel.MoveRight();
                break;
        }
    }

    private void OnNavigationKeyRepeat(Key key, CollectionSplitWindowViewModel viewModel)
    {
        // Moving an image multiple columns by accident is too easy if repeating is allowed
        if (key is not (Key.W or Key.Up or Key.S or Key.Down))
            return;

        // If showing a big image makes the window lag, a repeat can arrive before the already happened key release.
        // Waiting for pending input makes sure that a single press can't browse multiple images.
        Dispatcher.UIThread.Post(() =>
        {
            if (!heldKeys.Contains(key) || !viewModel.CanContinueBrowsing)
                return;

            if (key is Key.W or Key.Up)
            {
                viewModel.BrowsePrevious();
            }
            else
            {
                viewModel.BrowseNext();
            }
        }, DispatcherPriority.Background);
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
