using DualView.Client.Tests.Fixtures;
using Microsoft.Playwright;

namespace DualView.Client.Tests;

/// <summary>
///   Tests the common components on a page made for that
/// </summary>
[Parallelizable(ParallelScope.Self)]
[TestFixture]
[DevelopmentOnly]
public class ComponentTests : WebTestBase
{
    private ILocator LastEvent => Page.Locator("#last-event");

    [Test]
    public async Task DialogsReturnAnswers()
    {
        await OpenTestPageAsync();

        await ClickAsync("Confirmation");
        await Expect(Dialog).ToContainTextAsync("Is this good?");
        await Dialog.GetByRole(AriaRole.Button, new() { Name = "Yes" }).ClickAsync();
        await Expect(LastEvent).ToHaveTextAsync("answer yes");

        await ClickAsync("Confirmation");
        await Dialog.GetByRole(AriaRole.Button, new() { Name = "No", Exact = true }).ClickAsync();
        await Expect(LastEvent).ToHaveTextAsync("answer no");

        // Closing in any way must never count as an answer
        await ClickAsync("Confirmation");
        await Expect(Dialog).ToBeVisibleAsync();
        await Page.Keyboard.PressAsync("Escape");
        await Expect(LastEvent).ToHaveTextAsync("answer cancel");
        await Expect(Dialog).ToHaveCountAsync(0);
        await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Confirmation" })).ToBeFocusedAsync();
    }

    [Test]
    public async Task TextInputIsChecked()
    {
        await OpenTestPageAsync();
        await ClickAsync("Text input");
        var input = Dialog.GetByLabel("Write good").Last;
        await Expect(input).ToHaveValueAsync("bad");
        await Expect(input).ToBeFocusedAsync();
        await input.PressAsync("Enter");
        await Expect(Dialog.GetByRole(AriaRole.Alert)).ToHaveTextAsync("Not good");

        await input.FillAsync("good");
        await input.PressAsync("Enter");
        await Expect(LastEvent).ToHaveTextAsync("text good");
    }

    [Test]
    public async Task ErrorsAndNoticesAreShown()
    {
        AllowBrowserErrors = true;
        await OpenTestPageAsync();
        await ClickAsync("Error");
        await Expect(Dialog).ToContainTextAsync("Test failed");
        await Expect(Dialog).ToContainTextAsync("Reason of the failure");
        await SaveAllScreenshotsAsync("error");
        await Page.Keyboard.PressAsync("Escape");

        await ClickAsync("Notice");
        await Expect(Dialog).ToContainTextAsync("Some text");
        await Dialog.GetByRole(AriaRole.Button, new() { Name = "OK" }).ClickAsync();
        await Expect(Dialog).ToHaveCountAsync(0);
    }

    [Test]
    public async Task MenuWorksWithMouseAndKeyboard()
    {
        await OpenTestPageAsync();
        await ClickAsync("Test menu");
        await Page.GetByRole(AriaRole.Menuitem, new() { Name = "First" }).ClickAsync();
        await Expect(LastEvent).ToHaveTextAsync("menu 1");
        await Expect(Page.Locator(".menu:popover-open")).ToHaveCountAsync(0);

        await ClickAsync("Test menu");
        await Expect(Page.GetByRole(AriaRole.Menuitem, new() { Name = "First" })).ToBeFocusedAsync();
        await Page.Keyboard.PressAsync("ArrowDown");
        await Page.Keyboard.PressAsync("Enter");
        await Expect(LastEvent).ToHaveTextAsync("menu 2");
    }

    [Test]
    public async Task TextFields()
    {
        await OpenTestPageAsync();
        await Page.GetByLabel("Debounced").PressSequentiallyAsync("abc", new() { Delay = 30 });
        await Expect(LastEvent).ToHaveTextAsync("typed abc");

        var autocomplete = Page.GetByLabel("Autocomplete");
        await autocomplete.FillAsync("x");
        await Expect(Page.GetByRole(AriaRole.Option, new() { Name = "x two" })).ToBeVisibleAsync();
        await autocomplete.PressAsync("ArrowDown");
        await autocomplete.PressAsync("ArrowDown");
        await autocomplete.PressAsync("Enter");
        await Expect(LastEvent).ToHaveTextAsync("selected x two");
        await Expect(autocomplete).ToHaveValueAsync("x two");
        await autocomplete.PressAsync("Enter");
        await Expect(LastEvent).ToHaveTextAsync("entered x two");
    }

    [Test]
    public async Task TextCanBeCopied()
    {
        await Context.GrantPermissionsAsync(["clipboard-read", "clipboard-write"]);
        await OpenTestPageAsync();
        await ClickAsync("Copy");
        await Page.WaitForFunctionAsync("async () => await navigator.clipboard.readText() === 'copied text'");
    }

    [Test]
    public async Task OperationProgressIsShown()
    {
        await OpenTestPageAsync();
        await WaitForConnectionAsync();
        await ClickAsync("Operation");
        await Dialog.Locator(".btn-primary").ClickAsync(new() { Timeout = 20000 });
        await Expect(LastEvent).ToHaveTextAsync("operation completed True");
    }

    [Test]
    public async Task ItemsCanBeSelected()
    {
        await OpenTestPageAsync();
        var count = Page.Locator("#selected-count");

        await Item(5).ClickAsync();
        await Expect(count).ToHaveTextAsync("1");

        // Nothing is selected before this, so the range is from the clicked one to the selected one
        await Item(3).ClickAsync(new() { Modifiers = [KeyboardModifier.Shift] });
        await Expect(count).ToHaveTextAsync("3");
        await Expect(Item(4)).ToHaveAttributeAsync("aria-selected", "true");

        await Item(4).ClickAsync();
        await Expect(count).ToHaveTextAsync("2");

        await ClickAsync("Deselect all");
        await Expect(count).ToHaveTextAsync("0");
        await ClickAsync("Select all");
        await Expect(count).ToHaveTextAsync("250");
    }

    [Test]
    public async Task GridWorksWithKeyboard()
    {
        await OpenTestPageAsync();
        var count = Page.Locator("#selected-count");
        await Item(1).FocusAsync();
        await Page.Keyboard.PressAsync("ArrowRight");
        await Expect(Item(2)).ToBeFocusedAsync();
        await Page.Keyboard.PressAsync("Space");
        await Expect(Item(2)).ToHaveAttributeAsync("aria-selected", "true");
        await Page.Keyboard.PressAsync("Control+a");
        await Expect(count).ToHaveTextAsync("250");
        await Page.Keyboard.PressAsync("Enter");
        await Expect(Dialog).ToBeVisibleAsync();
    }

    [Test]
    public async Task ContextMenuIsShown()
    {
        await OpenTestPageAsync();
        await Item(2).ClickAsync(new() { Button = MouseButton.Right });
        var menu = Page.Locator(".menu:popover-open");
        await Expect(menu.GetByRole(AriaRole.Menuitem)).ToHaveTextAsync(["View", "Edit", "Select"]);
        await menu.GetByText("Select").ClickAsync();
        await Expect(Item(2)).ToHaveAttributeAsync("aria-selected", "true");
    }

    /// <summary>
    ///   A real click is slower than the default one in tests, so there is time for things to happen before the release
    /// </summary>
    [Test]
    public async Task ContextMenuStaysOpenAfterSlowClick()
    {
        await OpenTestPageAsync();
        var menu = Page.Locator(".menu:popover-open");

        foreach (var number in new[] { 3, 2 })
        {
            // The second time the menu of the other item is still open, but it doesn't cover this item. The mouse moves a
            // bit away from where the menu opens before the release.
            var area = (await Item(number).BoundingBoxAsync())!;
            var x = area.X + area.Width / 2;
            var y = area.Y + area.Height / 2;
            await Page.Mouse.MoveAsync(x, y);
            await Page.Mouse.DownAsync(new() { Button = MouseButton.Right });
            await Page.WaitForTimeoutAsync(300);

            // Firefox would close a menu that is already open when the button is released. Other browsers don't, so this
            // is checked separately.
            var edit = menu.Locator($"[href='edit/{Shared.Large.MediaIds[number - 1]}']");
            await Expect(edit).ToHaveCountAsync(0);
            await Page.Mouse.MoveAsync(x - 10, y - 10);
            await Page.Mouse.UpAsync(new() { Button = MouseButton.Right });
            await Page.WaitForTimeoutAsync(300);
            await Expect(menu).ToHaveCountAsync(1);
            await Expect(edit).ToBeVisibleAsync();
        }

        await Page.Mouse.ClickAsync(2, 2);
        await Expect(menu).ToHaveCountAsync(0);
    }

    [Test]
    public async Task ContextMenuWorksWithKeyboard()
    {
        await OpenTestPageAsync();
        var menu = Page.Locator(".menu:popover-open");
        await Item(4).FocusAsync();
        await Page.Keyboard.PressAsync("ContextMenu");
        await Expect(menu).ToHaveCountAsync(1);
        await Page.Keyboard.PressAsync("Escape");
        await Expect(menu).ToHaveCountAsync(0);
    }

    [Test]
    public async Task ItemsCanBeDragged()
    {
        await OpenTestPageAsync();

        // Moving one item within the grid, which must not also select it
        await DragAsync(Item(1), Item(4), 0.8f);
        await Expect(LastEvent).ToHaveTextAsync($"first to first at 4: {Shared.Large.Name} 1.png");
        await Expect(Item(4)).ToHaveAttributeAsync("title", $"{Shared.Large.Name} 1.png");
        await Expect(Page.Locator("#selected-count")).ToHaveTextAsync("0");

        // The whole selection to the empty grid
        await Item(1).ClickAsync();
        await Item(2).ClickAsync();
        var second = Page.GetByLabel("Second");
        await DragAsync(Item(2), second, 0.5f);
        await Expect(LastEvent).ToHaveTextAsync(
            $"first to second at 0: {Shared.Large.Name} 2.png, {Shared.Large.Name} 3.png");
        await Expect(second.Locator(".media-item")).ToHaveCountAsync(2);

        // Copying back
        await Page.Keyboard.DownAsync("Control");
        await DragAsync(second.Locator(".media-item").First, Item(1), 0.2f, async () =>
        {
            await Expect(Page.Locator(".drag-label")).ToHaveTextAsync("Copy 1 item");
            await Expect(Item(1)).ToHaveAttributeAsync("data-drop", "before");
            await SaveScreenshotAsync("dragging");
        });
        await Page.Keyboard.UpAsync("Control");
        await Expect(LastEvent).ToHaveTextAsync($"second to first at 0: {Shared.Large.Name} 2.png (copy)");
        await Expect(second.Locator(".media-item")).ToHaveCountAsync(2);
    }

    [Test]
    public async Task DraggingCanBeCanceled()
    {
        await OpenTestPageAsync();
        await DragAsync(Item(1), Item(4), 0.8f, () => Page.Keyboard.PressAsync("Escape"));
        await Expect(Page.Locator(".drag-label")).ToHaveCountAsync(0);
        await Expect(LastEvent).ToHaveTextAsync(string.Empty);

        // The next click works normally
        await Item(3).ClickAsync();
        await Expect(Item(3)).ToHaveAttributeAsync("aria-selected", "true");
    }

    [Test]
    public async Task OverlayChangesSelectionOfGrid()
    {
        await OpenTestPageAsync();
        await Item(1).DblClickAsync();
        await Expect(Dialog.Locator(".view-content")).ToBeVisibleAsync();
        await Expect(Page).ToHaveURLAsync(new Regex("#viewer$"));

        // The double click has selected and unselected the item
        await Expect(Dialog.GetByLabel("Selected")).Not.ToBeCheckedAsync();
        await Page.Keyboard.PressAsync("Space");
        await Expect(Dialog.GetByLabel("Selected")).ToBeCheckedAsync();
        await Page.Keyboard.PressAsync("ArrowRight");
        await Expect(Dialog.Locator("h2")).ToContainTextAsync("(2 / 250)");
        await Expect(Dialog.GetByLabel("Selected")).Not.ToBeCheckedAsync();
        await Page.Keyboard.PressAsync("Space");
        await Page.Keyboard.PressAsync("ArrowLeft");
        await Page.Keyboard.PressAsync("ArrowLeft");
        await Expect(Dialog.Locator("h2")).ToContainTextAsync("(250 / 250)");

        await Page.GoBackAsync();
        await Expect(Dialog).ToHaveCountAsync(0);
        await Expect(Page.Locator("#selected-count")).ToHaveTextAsync("2");

        // Going forward doesn't leave a wrong address
        await Page.GoForwardAsync();
        await Expect(Page).ToHaveURLAsync(new Regex("collection=\\d+$"));

        // Closing also removes the address
        await Item(1).DblClickAsync();
        await Expect(Dialog).ToBeVisibleAsync();
        await Page.Keyboard.PressAsync("Escape");
        await Expect(Dialog).ToHaveCountAsync(0);
        await Expect(Page).ToHaveURLAsync(new Regex("collection=\\d+$"));
    }

    private Task OpenTestPageAsync()
    {
        return OpenTestPageAsync(Shared.Large.Id);
    }

    private async Task OpenTestPageAsync(long collection)
    {
        await OpenAsync($"/development/components?collection={collection}");
        await Expect(Item(1)).ToBeVisibleAsync();
    }

    private Task ClickAsync(string button)
    {
        return Page.GetByRole(AriaRole.Button, new() { Name = button, Exact = true }).ClickAsync();
    }

    /// <param name="number">Starting from 1</param>
    private ILocator Item(int number)
    {
        return Page.GetByLabel("First").Locator($"> .media-item:nth-child({number})");
    }

    private async Task DragAsync(ILocator from, ILocator to, float horizontalPosition, Func<Task>? beforeDrop = null)
    {
        var start = await from.BoundingBoxAsync() ?? throw new Exception("Not visible");
        var end = await to.BoundingBoxAsync() ?? throw new Exception("Not visible");
        await Page.Mouse.MoveAsync(start.X + start.Width / 2, start.Y + start.Height / 2);
        await Page.Mouse.DownAsync();
        await Page.Mouse.MoveAsync(end.X + end.Width * horizontalPosition, end.Y + end.Height / 2,
            new() { Steps = 8 });

        if (beforeDrop != null)
            await beforeDrop();

        await Page.Mouse.UpAsync();
    }
}
