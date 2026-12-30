# Web UI feature parity plan

Goal: bring `DualView.Client` (Blazor WebAssembly) to almost full feature parity with `DualView.GUI`.

The work has five phases. Phases 1 and 2 are done by one main session, because everything else depends on them.
Phase 3 is split between subagents that each own separate files. Phases 4 and 5 are again done by the main session.

`AGENTS.md` applies to all code here. The GUI view models are the reference for behaviour: read the listed ones before
writing the web version, and match their confirmation texts and edge cases.

## Scope

### Included

| GUI window | Web version | Phase |
|---|---|---|
| MainWindow | `/` (exists, missing search, recursive search, menus) | 2 |
| ImageViewerWindow | `/view/{mediaId}` and an in-page overlay | 2 |
| Confirmation, Error, Information, Rename, TextInput windows | Dialogs | 1 |
| OperationStatusWindow | Dialog | 2 |
| TagEditorWindow, EditMediaFoldersWindow | Dialogs | 2 |
| MediaCollectionWindow | `/collection/{id}` | 3A |
| ReorderWindow | `/collection/{id}/reorder` | 3A |
| ImportWindow (Import tab), ImportSectionWindow | `/import`, `/import/section/{id}` | 3B |
| ImportWindow (Scan, Status and Missing Tags tabs) | `/import?tab=...` | 3C |
| TagManagerWindow | `/tags` | 3D |
| UploadWindow | `/upload` | 3E |
| SettingsWindow | `/settings` | 3F |
| MaintenanceToolsWindow | `/maintenance` | 3F |
| RestoreDeletedWindow | `/deleted` | 3F |
| AboutWindow | `/about` | 3F |
| MediaEditorWindow | `/edit/{mediaId}` | 3G |

### Left out on purpose

- Collection split view and automatic tagging. Their menu items are not shown on the web.
- Bulk export ("Export..." and "Export (selected)..." of collections). "Export..." of a single image in the viewer **is**
  included, as it is only a normal download from the existing content endpoint.
- MediaEditSelectorWindow. Creating a variant throws `NotSupportedException` in the shared client code already, and a
  TODO in the view model says that the window should go away. "Edit" opens the media editor directly.
- Desktop only things: connection failed window, window recovery, the Quit menu item, audio decoding, and deleting the
  local files after an upload (a browser can't do that).
- Code that nothing in the GUI uses: `FlowCanvas`, `ItemEditWindowBase`, `ItemThumbnailEditor`, `WorkflowFolderNode`,
  `InlineOperationStatusViewModel`, brush previews. Don't port these.
- Things that are also unfinished in the GUI: "Show collections this is in", and the ratings.

## Decisions

1. **Access from other devices.** The server stays limited to localhost for now, but gets login support, so that it can
   be exposed later. Without a login, only the Blazor files, static assets and the login itself can be fetched. After
   logging in, a cookie makes the normal APIs, images, videos and SignalR work. See phase 1, step 9.
2. **Browser extension opening the importer.** An open web importer (on the imports list) counts as an open importer if it answers the server
   in time. If it doesn't, the GUI is started like now. See phase 2, step 8.
3. **Visual style.** Plain Bootstrap look, with light and dark themes. The theme follows the system by default, and a
   cookie remembers a different choice for that browser. See phase 1, step 10.

## Rules for the web version

- **Windows become pages or dialogs.** Anything the GUI keeps open is a page with its own address, opened with a real
  link, so that opening it in a new tab gives the multi-window workflow. Short questions are dialogs.
- **The address holds the location** (item, page, sort, search), like in `Home.razor`. Use IDs in routes and put free
  text in the query string, as folder names may contain `/`, `?`, `#` and `.`.
- **The server is the shared state between tabs.** For example "Send to import" goes to the active section, and an open
  importer tab updates through SignalR.
- **All thumbnails go through `MediaThumbnail` inside `MediaGrid`**, which has the lazy loading. No plain `<img>` with a
  thumbnail address anywhere else.
- **Errors are always shown.** The GUI calls `ShowErrorWindow` in each catch block, the web calls the dialog service.
- **Ignore outdated results** when the user has already moved on, like `loadVersion` in `Home.razor` does.
- Unsubscribe from SignalR events in `Dispose`.
- **No fixed colours.** Use Bootstrap's theme variables (for example `var(--bs-tertiary-bg)`), so that both themes work.
- **New endpoints require access by default.** Only the ones listed in phase 1, step 9 may be anonymous.

## Phase 1: Foundation

Main session, no subagents.

1. **Turn off prerendering** in `App.razor` with `new InteractiveWebAssemblyRenderMode(prerender: false)`. It currently
   only shows a spinner, and it needs every injected service to also exist on the server: `IBackendAPI` doesn't, so any
   page using it would fail. Remove the `RendererInfo.IsInteractive` checks and the server stubs nothing uses anymore.
   This is also needed for the login: pages can be sent to anyone only because they never contain data.
2. **Register `IBackendAPI`** (`WebAPIProxy`) in the client `Program.cs`, and start using the existing
   `ServerLoggerProvider`. Its log request is currently neither awaited nor caught, so fix that first.
3. **Add missing SignalR events.** The server sends `CollectionUpdated` and `CollectionContentsUpdated`, but
   `SignalRServiceBase` doesn't listen to them. Add them to `ISignalRService` and the base class. The GUI gets them for
   free and doesn't need to use them.
   Also refresh the open page when the connection comes back, as updates are missed while disconnected.
4. **Application frame.** A header with links to all pages, connection status, and a narrow screen version.
5. **Dialog service** (`IDialogService`, with one host component in `MainLayout`), built on the HTML `<dialog>` element:
   - `ShowError(title, exception)`, `ShowNotice(message, title)`
   - `ShowConfirmation(title, question, allowCancel)` returning `bool?`, like `IWindowService`
   - `ShowTextInput(...)` and `ShowRename(...)` with validation
   - `Show<TComponent>(parameters)` for custom contents
6. **Small shared parts**: clipboard helper, menu and context menu component, pagination bar, debounced text field, and an
   autocomplete text field that ignores outdated results (used for tags, targets and section names).
7. **Move pure logic to `DualView.Shared/Utils`** with unit tests, and make the GUI call it, so there are no two copies:
   - moving items in an ordered list (`MoveMediaForReorder`, `MoveMediaAsync`)
   - reversing all or only the selected items (`ReverseImagesAsync`, `ReverseItems`)
   - Shift selection ranges. The collection and import views behave differently here, so keep both variants
   - similarity group markers and texts (`UpdateSimilarityGroupMarkers`, `FormatSimilarityGroup*`)
   - crop rectangle calculation (`OnMouseCropPress`)
8. **Browser test setup** in `DualView.Client.Tests`, replacing the placeholder that opens playwright.dev. A fixture
   starts the server on a free port with `XDG_DATA_HOME` in a temporary folder, and creates test data: nested folders, a
   folder with 250 collections, a collection of 250 images, a video, an empty collection, and an import section. It must
   never touch the real data folder or port 7362. Port the checks for the main window as the first tests.
9. **Login support**, with ASP.NET Core's own cookie authentication and authorization instead of a custom solution:
   - Replace `LocalhostOrBearerTokenMiddleware` with a fallback authorization policy that accepts either a localhost
     connection or a valid login cookie. A fallback policy also covers endpoints added later, and unknown addresses.
     The bearer token part is only a TODO that always rejects, so it can be dropped.
   - Allow anonymous access only to static assets, the Blazor page, and `api/v1/Auth/login` and `api/v1/Auth/status`.
     All other APIs, both SignalR hubs and the extension's websocket need access.
   - Return a plain 401 from APIs, not a redirect to a login page. Check that `UseStatusCodePagesWithReExecute` doesn't
     turn it into the not found page.
   - One password without user names. Store only its hash (`PasswordHasher`), in a new table. It must **not** be added to
     `DualViewSettings`, as that object is sent to clients. While no password is set, other devices are rejected like now.
   - The password can only be set or changed from localhost. Changing it logs out all browsers, by storing a random
     stamp in both the table and the cookie.
   - Cookie: `HttpOnly`, `SameSite=Strict`, `Secure` when using HTTPS, and long lived. Keep the data protection keys in
     the data folder so that logins survive restarts. Limit the rate of login attempts.
   - The client asks for the status at startup and shows the login screen instead of the page. Do the same if any
     request later returns 401, and keep the address so that the user continues where they were. Add a log out button
     when logged in with a cookie.
   - **Trap:** behind a reverse proxy on the same computer every request seems to come from localhost, which would skip
     the login completely. Treat requests with `Forwarded` or `X-Forwarded-*` headers as remote, and add an
     `AlwaysRequireLogin` option to `server-config.yaml` for proxies that don't send them. The tests use the option too.
     The GUI has no login, so it can't connect while the option is on. Document this.
   - The listen address doesn't change. Exposing the server stays a separate choice in `server-config.yaml`, and the
     documentation must say to use HTTPS for it.
   - Test without a login: API, thumbnail, content, both hubs and the extension's websocket are rejected, and the login
     screen loads. Also test logging in, a wrong password, a password change, and a restart.
10. **Light and dark theme.** The included Bootstrap 5.3 supports this with the `data-bs-theme` attribute.
    - A toggle in the header with Automatic, Light and Dark. Automatic is the default and stores no cookie.
    - `App.razor` runs on the server and can read the cookie, so it writes the attribute to the page directly. For
      automatic, a tiny script in `<head>` sets it from `prefers-color-scheme` and follows later changes. Both happen
      before the first paint, so there is no flash of the wrong theme.
    - Replace the fixed colours in `Home.razor.css` and `MediaGrid.razor.css`, and make the black folder icon visible on
      a dark background.

Done when: the main window works as before in both themes, all dialogs work, the login tests pass, the GUI still connects
from localhost, and the solution and all tests pass.

## Phase 2: Common components and first complete views

Main session, no subagents. The viewer and main window are finished here because using the common components for real is
what shows whether their interfaces are good enough to give to several agents.

1. **`MediaGrid` additions**
   - selection with click, Shift ranges, select and deselect all, and a `SelectedIds` state owned by the page
   - separate open and select actions: the main window opens on click, selectable grids select on click and open with
     double click, like the GUI
   - context menu: View, Edit, Select, Manage Folders
   - drag and drop within a grid and between grids, with a before / after marker, Ctrl for copying, and dragging the
     whole selection. Do the pointer handling in the JavaScript module and report only the final drop to C#
   - a content slot after items, for the similarity group markers
   - item sources other than media and collections: scanned media (`api/v1/scannedCollection/{id}/thumbnail/{mediaId}`)
     and local files with object URLs
   - a version value in thumbnail addresses, so that a thumbnail updates after the media is edited
   - **performance check with 2000 items**, which is the largest page size in the GUI. If rendering is too slow, add row
     virtualization now, as it changes how selection and dragging work
2. **`MediaView`**: full size image or video with zooming towards the cursor, panning and view reset. Keep zoom and pan in
   JavaScript. Middle button panning needs its browser default blocked, and touch needs pinch and drag. Show a clear
   message with a download link for formats the browser can't show (for example MKV and TIFF).
3. **Viewer** (`ImageViewerWindowViewModel`): browse with the arrow keys and wrap around, first and last, position text,
   tags, info, copy ID, delete and restore, send to import, redetect type, edit tags, edit, download, refresh.
   - Two ways to show the same component: the `/view/{mediaId}?collection={id}` page, and an overlay on top of a grid.
     The overlay is needed where Space changes the selection of the grid below (importer and scans). Back closes it.
   - Browsing goes through an interface like the GUI's `ICollectionBrowse` and `IMediaSelectionBrowse`.
   - Keep the position when the shown image was removed from the collection (`previousBrowseIndex`).
4. **Folder picker** (`FolderPickerViewModel`): navigate, search, enter a path, create a folder, copy and paste a path.
5. **Tag editor** (`TagEditorViewModel`): works for media, collections and upload sections, with several targets at once
   and counts, suggestions, a flash on invalid tags, and deleting from all targets.
6. **Dialogs**: tag editor, manage folders (`EditMediaFoldersWindowViewModel`), and operation progress with pause, resume
   and cancel (`OperationStatusWindowViewModel`).
7. **Finish the main window**: search with a delay, recursive search, "Full View", context menus, folder renaming, and
   opening images in the viewer.
8. **Prepare for phase 3.** Create every phase 3 page as an empty stub with its final route, link to all of them, and
   create the `/import` page with its tab bar and one empty component per tab. After this, agents don't need to edit
   shared files.
   Also make the `/import` page answer the server's `ShowImporter` with `ImporterShown`, like `GUISignalRService` does:
   - Only while the page is open and loaded. Other web pages don't answer, so that the GUI is still started.
   - The server repeats the message every 3 seconds and starts the GUI after about 3 seconds at the earliest (30 if an
     importer was shown recently). This already is the wanted timeout, so the server doesn't need changes. A tab that
     the browser has suspended doesn't answer, and the GUI starts.
   - A page can't bring its own tab to the front, so change the tab title until the tab is visited.
   - If the GUI is already running, it also gets the message and opens its importer. Leave this as it is.
   - Test that the server gets the answer from `/import`, and doesn't from other pages.
9. **Write `DualView.Client/README.md`**: how to use the common components, with a short example of each, and how to run
   the tests. This is what the agents read first.

Done when: the main window and viewer are at parity and tested, the 2000 item check has passed, the trimmed Release build
works, and **everything is committed**. Agent worktrees are created from a commit, so uncommitted work would be missing.

## Phase 3: Bulk implementation with subagents

Each package is a separate part of the GUI with its own files. Run them in two waves to keep the number of simultaneous
builds, servers and browsers reasonable, and to let the first wave reveal problems in the common components.

- **Wave 1:** A, B, C, D (the largest, and those that use the common components the most)
- **Between the waves:** the main session merges, fixes common component problems, and updates the client README
- **Wave 2:** E, F, G

### Packages

**A. Collection view and reorder** (`MediaCollectionWindowViewModel`, `ReorderWindowViewModel`)
- Search, sort, reverse, page size, pages with their own scroll positions, statistics, tags, info
- Reorder by dragging within a page, then "Save Order" (`ReorderCollectionPageAsync`), and warn about unsaved changes
- Remove selected with the preview question, undo, delete selected, send to import
- Delete or restore the collection, and delete with images, with all the GUI's confirmations. The Uncategorized
  collection can't be deleted
- Paired image mode, visual similarity sort, find most similar, exit special mode
- Reorder page with the main list and workspace
- Refresh from `OnCollectionContentsUpdated`, but don't throw away an unsaved order

**B. Importer: Import tab** (`ImportSectionViewModel`, `ImportSectionWindowViewModel`, import parts of
`ImportWindowViewModel`)
- Section list, search or create, recent names, active section, target new section
- Section: name with delayed saving, options, target folder, section tags, image tag editor with a large preview, big
  previews, collapse, clone, delete, pop-out page
- Import all or selected, prevent full import, automatic deselect, status text
- Reorder, drag between sections with move and copy, reverse, remove selected
- Both similarity sorts and the group markers
- Update from the server without losing the selection, scroll position or text being typed

**C. Importer: Scan, Status and Missing Tags tabs** (`ScannedCollectionViewModel`, the rest of `ImportWindowViewModel`)
- Scans: progress, pause, resume, resume skipping current, delete, target name, selection stored on the server, accept.
  The GUI polls the status of each scan every second: only do that while the tab is shown
- Status: up to 1000 events, live events received during loading, acknowledge matching events, open and copy addresses,
  clear, skip current retries. Only make `http` and `https` addresses into links
- Missing tags: grouping, sort by frequency, ignore, create, quick create as artist or character, reset ignored, clear
  current detections

**D. Tag manager** (`TagManagerWindowViewModel`)
- Tags: search, create, edit, aliases, implied tags, merge
- Modifiers and super aliases: search, create, edit
- Check that aliases are free before changing anything, like the GUI does
- `/tags?new={name}` fills in a new tag, used by the tag editor and missing tags

**E. Upload** (`UploadWindowViewModel`)
- Choose or drop files, skip unsupported types, ask about duplicates, lazy local previews, select, remove, reverse
- Target section name with suggestions
- Upload one at a time so that the order is kept, with progress, errors per file, and retrying the failed ones
- Traps: `ImportMedia` throws without a `sourcePath`, so give it the file name. `OpenReadStream` only allows about 500 kB
  by default, and the server limit is 50 MB, so check the size first. Release object URLs when removing files. Detect
  duplicates by name, size and modification time, as browsers don't give the path

**F. Settings, maintenance, restore deleted, about** (`SettingsWindowViewModel`, `MaintenanceToolsWindowViewModel`,
`RestoreDeletedWindowViewModel`)
- Settings: all of the GUI's fields. The media folder is a text field, as it is a path on the server. Label audio
  buffering as affecting only the desktop app. Secrets are hidden by default, and the plugin key can be copied and
  regenerated. Don't overwrite unsaved changes when settings change elsewhere
- Setting, changing and removing the web login password, with the fields only shown on localhost
- Maintenance: the three operations with the progress dialog and result list
- Restore: media with pages, folders, collections, and the warning about unbalanced paired collections

**G. Media editor** (`MediaEditorWindowViewModel`)
- Crop with number fields and with two clicks on the image, with a crosshair and selection box
- Preview from `api/v1/Media/{id}/previewChanges`. This is a POST, so show the response through an object URL. Limit to
  one request per 500 ms and cancel outdated ones
- Save, revert, warn about unsaved changes, refuse deleted media
- Right and bottom crop have unusual semantics, so use the shared calculation from phase 1

### How to run the agents

- One `general-purpose` agent per package, with `isolation: "worktree"`. Sharing one folder would make parallel builds
  overwrite each other's `obj` files. `Backend/Plugins/Private` is a git-ignored link that won't exist in the worktrees,
  which is fine: the solution has been checked to build without those plugins.
- Each agent uses its own free port and temporary data folder through the test fixture.
- Agents may only add or edit files of their own package. If a common component, shared interface or server code needs a
  change, the agent describes it in its report, and works around it if possible. The main session makes the change once.
- Agents commit to their worktree branch, and don't merge, push, or run `make install`.

Prompt template:

> Implement package **{letter}: {name}** of `DualView.Client/WebUIPlan.md`. First read `AGENTS.md`,
> `DualView.Client/README.md`, the "Scope" and "Rules" parts of the plan, and your package. Then read these GUI files,
> which define the behaviour: {files, with the matching .axaml and .axaml.cs}.
>
> You own only: {files}. Don't edit other files. Describe any needed change to common code in your report instead.
>
> Write browser tests in `DualView.Client.Tests/{Name}Tests.cs` that cover each bullet of your package. Build the
> solution, run your tests, and look at screenshots at 1280 and 400 pixels wide in both themes. Never use port 7362 or the real data
> folder. Commit to your branch.
>
> Report: what works, GUI behaviour that is missing or different and why, common code changes you need, and the exact
> test results.

After each wave, the main session, for every branch: reads the diff, compares it with the GUI view model, checks that only
owned files changed, merges, and runs all tests. Don't rely on the agent's report alone.

## Phase 4: Integration

Main session.

1. Make the requested common changes, and remove the agents' workarounds and any duplicated helpers.
2. Test workflows that cross packages, in several tabs at once:
   - upload, section, import, collection, viewer, edit, updated thumbnail
   - collection, send to import, and the importer in another tab updating
   - missing tag, tag manager, and the tag disappearing from the list
   - delete, restore, and undo of a removal
   - the GUI and the web open at the same time, with changes showing in both
   - server restart while pages are open
   - all pages with `AlwaysRequireLogin` on, including images, videos, uploads and live updates
   - the browser extension with the web importer open, closed, and in a background tab
3. Go through every command and binding in the GUI `.axaml` files, and mark each as done, left out on purpose, or missing.
   Fix the missing ones.
4. Run `/code-review` and `/security-review` on the complete change.

## Phase 5: Finishing

1. **Test the trimmed Release build with all of the browser tests**, not only the development build. Trimming has already
   broken the client once: only the published build failed to read `Tuple` responses.
2. Performance with a large collection, a long importer session, and memory use after viewing many images.
3. Keyboard use, focus in dialogs, labels, both themes, and narrow screens for every page.
4. Document the login and how to expose the server safely in the main `README.md`, and move the lasting parts of this plan to `DualView.Client/README.md`. Then delete this
   file.

## Main risks

| Risk | Handling |
|---|---|
| Blazor is slow with 2000 selectable items | Measured in phase 2, before anything depends on the grid |
| Common components don't fit all of the views | Viewer and main window use them first, fixes between the waves |
| Live updates overwrite what the user is doing | Named in packages A, B and F, and needs a test in each |
| Destructive actions without the GUI's safety questions | Tests must cover both accepting and cancelling |
| Works in development but not when published | Release check at the end of phase 2 and in phase 5 |
| A mistake in the login exposes private media | Access needed by default, framework authentication, tests for each type of content, and `/security-review` before the first use from another device |
| GUI breaks from moving logic to `Shared` | Only small pure functions are moved, each with unit tests first |
