# DualView web UI

A Blazor WebAssembly version of the desktop app (`DualView.GUI`), served by `DualView.Server`. The desktop app's view
models are the reference for how things should work. The code style is in `AGENTS.md`.

## Structure

- `Pages/`: one component per page. `Pages/Development` is only in Debug builds.
- `Components/Shared`: common components. Other folders in `Components` belong to a specific feature.
- `Models/`: items for the grid and the viewer, selection, and browsing.
- `Services/`: dialogs, live updates, clipboard, viewer overlay, login.
- Scripts are next to their component as `Name.razor.js`, and styles as `Name.razor.css`.

### Left out on purpose

- Collection split view, automatic tagging, and exporting multiple images. A single image can be exported in the viewer.
- Selecting an edited variant of media, as the desktop app can't create those anymore either.
- Things a browser can't do or doesn't need: deleting local files after an upload, window recovery, and quitting.

## Rules

- Windows of the desktop app are pages with their own address, opened with real links, so that they can be opened in a
  new tab. Short questions are dialogs.
- The address holds the location: item, page, sort, search. Use IDs in the route and put text in the query, escaped with
  `Uri.EscapeDataString` or `Navigation.GetUriWithQueryParameters`.
- The server is the state shared between tabs. Listen to SignalR events to notice changes from elsewhere, and don't let
  them overwrite what the user is currently doing.
- All thumbnails are shown with `MediaGrid`, as it has the lazy loading.
- Show all errors with the dialog service. Don't only log them.
- Ignore results that arrive after the user has moved on. See `loadVersion` in `Home.razor`.
- No fixed colours. Use Bootstrap's variables, like `var(--bs-tertiary-bg)`, so that both themes work.
- Pages need to work with a width of 400 pixels.
- There is no prerendering. Services only need to be registered in this project.
- New APIs on the server require access by default. Don't add `[AllowAnonymous]`.
- The published build is trimmed. Types that are only used through reflection may be missing from it.

## Pages and live components

Inherit `LiveComponentBase` in anything that uses data from the server. It has `Database`, `BackendAPI`, `SignalR`,
`Dialogs` and `Navigation`.

```razor
@page "/example/{Id:long}"
@inherits LiveComponentBase

<button type="button" class="btn btn-danger" @onclick="Delete">Delete</button>

@code {
    [Parameter]
    public long Id { get; set; }

    // Always add and remove event listeners in these
    protected override void Subscribe()
    {
        SignalR.OnCollectionUpdated += OnCollectionUpdated;
    }

    protected override void Unsubscribe()
    {
        SignalR.OnCollectionUpdated -= OnCollectionUpdated;
    }

    // Called when the connection comes back, as updates may have been missed
    protected override Task RefreshAsync()
    {
        return Load();
    }

    // Shows an error dialog if this fails
    private Task Delete()
    {
        return TryAsync("Failed to delete collection", () => Database.DeleteCollectionAsync(Id));
    }

    // Event handlers aren't called by Blazor, so they need this. Also updates the component afterward.
    private void OnCollectionUpdated(long id)
    {
        if (id == Id)
            RunInBackground("Failed to refresh", Load);
    }
}
```

If the page needs `DisposeAsync`, call `Dispose()` in it, as Blazor only calls one of them. Override `OnDispose` for
normal cleanup.

Pages with unsaved changes ask about losing them with a `NavigationLock`. Use `IsCurrentPage(context.TargetLocation)` to
not ask when only the viewer is opened or closed.

Many database methods throw instead of returning null when something doesn't exist. Use
`Requests.GetOrNullAsync(() => Database.GetMediaFileAsync(id))` when that is an expected situation.

## Dialogs

```csharp
Dialogs.ShowError("Failed to save", exception);
Dialogs.ShowNotice("Nothing is selected");

// True for yes, false for no, null when canceled. Only continue when this is exactly what is wanted.
if (await Dialogs.ShowConfirmation("Delete?", "Delete this collection?") != true)
    return;

// Return a message to keep the dialog open, or null to accept. ShowRename is similar.
await Dialogs.ShowTextInput("New", "Name:", null, async name =>
{
    if (string.IsNullOrWhiteSpace(name))
        return "Name is required";

    await Create(name);
    return null;
});

// Ready-made dialogs
await TagEditorDialog.ShowForCollection(Dialogs, collectionId).Result;
ManageFoldersDialog.Show(Dialogs, item);
var status = await OperationDialog.ShowAsync(Dialogs, "Sorting", operationId, closeOnSuccess: true);

// Any component. It gets a cascading DialogReference parameter to close itself with.
var result = await Dialogs.Show<MyDialog>("Title", new() { [nameof(MyDialog.Id)] = id }, DialogSize.Large).Result;
```

`OperationDialog.ShowAsync` returns null if the user hid the dialog before the operation finished, so don't use results
of the operation without checking `Completed` and `Error`. Use the `dialog-message` and `dialog-buttons` classes in
custom dialogs.

## Media grid

```razor
<MediaGrid Items="items" GetItemUrl="i => ViewerService.GetPageUrl(i.Id, CollectionId)"/>
```

Without a selection, items are links that open with a click. With one, a click selects and a double click opens:

```razor
<MediaGrid Items="items" Selection="selection" RangeMode="RangeSelectionMode.Bidirectional"
           OnOpen="i => Viewer.Show(i, browse)" DragGroup="sections" DragTag="this" OnDrop="HandleDrop">
    <MenuContent Context="item">
        <MenuItem OnClick="() => Remove(item)">Remove</MenuItem>
    </MenuContent>
    <AfterItem Context="item">
        @* On top of the item, position this with CSS. The gap between items is 0.6rem. *@
    </AfterItem>
</MediaGrid>

@code {
    private readonly GridSelection selection = new();
    private List<MediaItem> items = [];
}
```

- `MediaItem.From` creates items from server data, `FromScan` from scanned media, and `FromLocalFile` from object URLs.
- **Replace the list when the items change**, don't modify it. A new list is how the grid notices that it has new items.
- The page owns the `GridSelection`. It isn't changed automatically when items are loaded again, so call
  `selection.RemoveMissing(items)` or `selection.Clear()`. Listen to `selection.OnChanged` if the page shows something
  based on it. `selection.GetInOrder(items)` gets the IDs in the order they are shown.
- The grid scrolls by itself and fills its parent, which needs a height. Use `Scrolls="false"` to instead have the grid
  as high as its contents. Then the page scrolls.
- Give a different `ScrollKey` to each grid if a page has several of them.
- `ItemWidth` and `ItemHeight` change the size, `ShowNames` hides the names.
- Dragging works between grids with the same `DragGroup`. The grid never moves anything itself: `OnDrop` is called on the
  receiving grid with a `GridDrop`. For moving within a grid use
  `ListOrderUtils.MoveItems(items, drop.Items.Contains, drop.Index)`. Dragging doesn't work with touch.
- Thumbnails are automatically loaded again when their media changes.
- 2000 items work without problems. `GridPerformanceTests` measures this.

## Viewer

- As a page: link to `ViewerService.GetPageUrl(mediaId, collectionId)`.
- On top of the current page: inject `ViewerService` and call `Show(item, browse)`. Use this when the selection needs to
  be changed while viewing, or for items that aren't on the server.

`ListBrowse(() => items, selection)` browses the items of a grid, and `CollectionBrowse` a collection on the server.

`MediaView` is only the image or the video with zooming and panning. It fills its parent. `OnImageClicked` and `Overlay`
(SVG elements) use the pixels of the image as coordinates. Set `ViewKey` to keep the zoom when the address changes.

```razor
<MediaView Url="@previewUrl" ViewKey="@($"edit-{MediaId}")" Type="MediaType.Png" ShowCrosshair="true"
           OnImageClicked="p => SetCorner(p.X, p.Y)">
    <Overlay>
        <rect x="10" y="10" width="50" height="50" fill="none" stroke="red"
              style="stroke-width: var(--screen-pixel)"/>
    </Overlay>
</MediaView>
```

## Other components

```razor
<TagEditor Source="TagSource.UploadSection" TargetIds="[sectionId]"/>
<TagEditor Source="TagSource.Media" TargetIds="selection.GetInOrder(items)" Title="Image tags"/>

<div style="height: 20rem"><FolderPicker @bind-Path="path"/></div>

<PaginationBar Page="page" TotalPages="PaginationBar.CalculateTotalPages(count, PageSize)" OnPageSelected="GoToPage"/>

<MenuButton Text="Actions">
    <MenuItem Href="@url">Opens a page</MenuItem>
    <MenuItem OnClick="Delete" Dangerous="true">Does something</MenuItem>
    <MenuItem OnClick="Toggle" Checked="enabled">An option</MenuItem>
</MenuButton>

@* Reports changes after a pause in typing, and doesn't lose unreported text when Value changes *@
<DebouncedInput Value="@name" ValueChanged="SaveName" aria-label="Name"/>

@* Searches must not be reported anymore after the page has changed *@
<DebouncedInput Value="@SearchText" ValueChanged="Search" ReportWhenRemoved="false" type="search" aria-label="Search"/>

<AutocompleteInput @bind-Value="name" Search="s => Database.SearchCollectionNamesAsync(s)" OnEnter="Accept"
                   aria-label="Collection"/>
```

- `ClipboardService` has `CopyAsync` and `ReadAsync`, which show a message if the browser doesn't allow them.
- Tabs of the importer inherit `ImporterTabBase`. All of them exist all the time, so check `Active` before doing
  something repeatedly.

## Scripts

Use `ScriptLoader` instead of `IJSRuntime`. It loads a script when it is first used, and logs problems instead of
breaking the page.

```csharp
module = Scripts.Get("./Pages/Example.razor.js");
await module.InvokeVoidAsync("doSomething", element);
var controller = module.GetObject("createController", element, DotNetObjectReference.Create(this));
```

Dispose the modules and references in `DisposeAsync`.

## Tests

`DualView.Client.Tests` has browser tests using Playwright. They start a real server on a free port with a temporary data
folder. They must never use the normal port (7362) or the real data folder. `ffmpeg` is needed for the test videos.

```sh
dotnet build DualView.sln
pwsh DualView.Client.Tests/bin/Debug/net11.0/playwright.ps1 install chromium
DualView.Client.Tests/bin/Debug/net11.0/DualView.Client.Tests --filter "FullyQualifiedName~ViewerTests"
```

- Inherit `WebTestBase`. It opens pages, saves screenshots (to `screenshots` in the build output), and fails the test if
  there are errors in the browser. Set `AllowBrowserErrors` in tests that cause errors on purpose.
- `Shared` has data for tests that only read. Tests that change something need to create their own data with `Data`.
- Call `WaitForConnectionAsync` before changing something on the server that the page should react to.
- Add new pages to `AccessibilityTests` and `RequiredLoginTests`.
- Test destructive actions both by accepting and by canceling them.
- To test the trimmed release build, publish the server and set `DUALVIEW_TEST_SERVER` to the path of the published
  `DualView.Server`. Tests with `[DevelopmentOnly]` are then skipped.
