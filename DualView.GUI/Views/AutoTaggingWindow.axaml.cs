using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using DualView.GUI.ViewModels;

namespace DualView.GUI.Views;

public partial class AutoTaggingWindow : Window
{
    private ScrollViewer? itemsScrollViewer;
    private ItemsPresenter? visibleItemsPresenter;
    private bool suppressNextRightRelease;

    public AutoTaggingWindow()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnHandledKeyDown, RoutingStrategies.Bubble, true);
        AddHandler(PointerPressedEvent, OnWindowPointerPressed, RoutingStrategies.Tunnel, true);
        AddHandler(PointerReleasedEvent, OnWindowPointerReleased, RoutingStrategies.Tunnel, true);
        AddHandler(RightTappedEvent, OnWindowRightTapped, RoutingStrategies.Bubble, true);
        VisibleItemsControl.TemplateApplied += OnVisibleItemsTemplateApplied;
    }

    internal static AutoTagPendingTagViewModel? FindPendingTagViewModel(object? source)
    {
        if (source is Visual visual)
        {
            var current = visual;
            while (current != null)
            {
                if (current is StyledElement { DataContext: AutoTagPendingTagViewModel pendingTag })
                    return pendingTag;

                if (current is ContentPresenter { Content: AutoTagPendingTagViewModel contentTag })
                    return contentTag;

                current = current.GetVisualParent();
            }
        }

        if (source is StyledElement styled)
        {
            var currentStyled = styled;
            while (currentStyled != null)
            {
                if (currentStyled.DataContext is AutoTagPendingTagViewModel pendingTag)
                    return pendingTag;

                if (currentStyled is ContentPresenter { Content: AutoTagPendingTagViewModel contentTag })
                    return contentTag;

                currentStyled = currentStyled.Parent;
            }
        }

        return null;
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
        VisibleItemsControl.TemplateApplied -= OnVisibleItemsTemplateApplied;
        visibleItemsPresenter?.RemoveHandler(RequestBringIntoViewEvent, OnItemsRequestBringIntoView);
        visibleItemsPresenter = null;
        itemsScrollViewer = null;

        if (DataContext is AutoTaggingWindowViewModel viewModel)
        {
            viewModel.CloseRequested -= OnCloseRequested;
            viewModel.ScrollToTopRequested -= OnScrollToTopRequested;
        }

        base.OnClosed(e);
    }

    private void OnVisibleItemsTemplateApplied(object? sender, TemplateAppliedEventArgs e)
    {
        visibleItemsPresenter?.RemoveHandler(RequestBringIntoViewEvent, OnItemsRequestBringIntoView);
        itemsScrollViewer = e.NameScope.Find<ScrollViewer>("PART_ScrollViewer");
        visibleItemsPresenter = e.NameScope.Find<ItemsPresenter>("PART_ItemsPresenter");
        visibleItemsPresenter?.AddHandler(RequestBringIntoViewEvent, OnItemsRequestBringIntoView,
            RoutingStrategies.Bubble);
    }

    private void OnCloseRequested(object? sender, EventArgs e)
    {
        Close();
    }

    private void OnScrollToTopRequested(object? sender, EventArgs e)
    {
        var scrollViewer = itemsScrollViewer ?? VisibleItemsControl.FindDescendantOfType<ScrollViewer>();
        if (scrollViewer != null)
            scrollViewer.Offset = new Vector(0, 0);
    }

    private static void OnItemsRequestBringIntoView(object? sender, RequestBringIntoViewEventArgs e)
    {
        // Prevent child focus / click / layout changes from making the outer list scroll unexpectedly
        e.Handled = true;
    }

    private void OnWindowPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var properties = e.Properties;
        if (!properties.IsRightButtonPressed &&
            properties.PointerUpdateKind != PointerUpdateKind.RightButtonPressed)
        {
            return;
        }

        var pendingTag = FindPendingTagViewModel(e.Source) ??
                         FindPendingTagViewModel(this.InputHitTest(e.GetPosition(this)));
        if (pendingTag != null)
        {
            suppressNextRightRelease = true;
            pendingTag.Remove();
            e.Handled = true;
        }
    }

    private void OnWindowPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!suppressNextRightRelease)
            return;

        if (e.InitialPressMouseButton == MouseButton.Right ||
            e.Properties.PointerUpdateKind == PointerUpdateKind.RightButtonReleased)
        {
            suppressNextRightRelease = false;
            e.Handled = true;
        }
    }

    private void OnWindowRightTapped(object? sender, TappedEventArgs e)
    {
        if (suppressNextRightRelease)
        {
            suppressNextRightRelease = false;
            e.Handled = true;
            return;
        }

        var pendingTag = FindPendingTagViewModel(e.Source) ??
                         FindPendingTagViewModel(this.InputHitTest(e.GetPosition(this)));
        if (pendingTag != null)
        {
            pendingTag.Remove();
            e.Handled = true;
        }
    }

    private void OnManualTagTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (sender is AutoCompleteBox { DataContext: AutoTaggingItemViewModel item, SelectedItem: null, Text: var text }
                autoComplete &&
            autoComplete.IsKeyboardFocusWithin)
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
