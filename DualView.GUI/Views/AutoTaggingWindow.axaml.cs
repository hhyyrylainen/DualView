using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using DualView.GUI.ViewModels;

namespace DualView.GUI.Views;

public partial class AutoTaggingWindow : Window
{
    public AutoTaggingWindow()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnHandledKeyDown, RoutingStrategies.Bubble, true);
        VisibleItemsControl.AddHandler(RequestBringIntoViewEvent, OnItemsRequestBringIntoView,
            RoutingStrategies.Bubble);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is AutoTaggingWindowViewModel viewModel)
        {
            viewModel.CloseRequested -= OnCloseRequested;
            viewModel.CloseRequested += OnCloseRequested;
            viewModel.ScrollToTopRequested -= OnScrollToTopRequested;
            viewModel.ScrollToTopRequested += OnScrollToTopRequested;
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        if (DataContext is AutoTaggingWindowViewModel viewModel)
        {
            viewModel.CloseRequested -= OnCloseRequested;
            viewModel.ScrollToTopRequested -= OnScrollToTopRequested;
        }

        base.OnClosed(e);
    }

    private void OnCloseRequested(object? sender, EventArgs e)
    {
        Close();
    }

    private void OnScrollToTopRequested(object? sender, EventArgs e)
    {
        ItemsScrollViewer.Offset = new Vector(0, 0);
    }

    private static void OnItemsRequestBringIntoView(object? sender, RequestBringIntoViewEventArgs e)
    {
        // Prevent child focus / click / layout changes from making the outer list scroll unexpectedly
        e.Handled = true;
    }

    private void OnManualTagTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (sender is AutoCompleteBox { DataContext: AutoTaggingItemViewModel item, SelectedItem: null, Text: var text })
        {
            _ = item.LoadSuggestionsAsync(text ?? string.Empty);
        }
    }

    private void OnHandledKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;

        if (e.Source is Control control)
        {
            var autoComplete = control as AutoCompleteBox ?? control.FindAncestorOfType<AutoCompleteBox>();
            if (autoComplete is { DataContext: AutoTaggingItemViewModel item })
            {
                _ = item.AddManualTagAsync(item.TagInputText);
                e.Handled = true;
            }
        }
    }
}
