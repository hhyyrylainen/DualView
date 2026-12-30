using DualView.Client.Tests.Fixtures;
using DualView.Shared.Models.Enums;
using Microsoft.Playwright;

namespace DualView.Client.Tests;

/// <summary>
///   Creating, editing and merging of tags, modifiers and super aliases
/// </summary>
[Parallelizable(ParallelScope.Self)]
[TestFixture]
public class TagManagerTests : WebTestBase
{
    private ILocator CreateForm => Page.GetByRole(AriaRole.Region, new() { NameRegex = new Regex("^Create New") });
    private ILocator EditForm => Page.GetByRole(AriaRole.Region, new() { NameRegex = new Regex("^Edit") });
    private ILocator Found => Page.GetByRole(AriaRole.Navigation, new() { NameRegex = new Regex("^Found") })
        .GetByRole(AriaRole.Link);
    private ILocator SearchField => Page.GetByRole(AriaRole.Searchbox);
    private ILocator NothingFound => Page.GetByText("Nothing found").Filter(new() { Visible = true });
    private ILocator SaveButton => EditForm.GetByText("Save Changes");

    [Test]
    public async Task TagsCanBeSearched()
    {
        var name = UniqueTag("searched");
        var alias = UniqueTag("other name");
        var id = await CreateTagAsync(name);
        await Server.Database.CreateTagAliasAsync(id, alias);

        await OpenAsync("/tags");
        await Expect(Page.GetByText("Search to find tags")).ToBeVisibleAsync();
        await SearchField.FillAsync(name.ToUpperInvariant());
        await Expect(Found).ToHaveTextAsync([name]);

        await SearchField.FillAsync(alias);
        await Expect(Page).ToHaveURLAsync(new Regex("search=other"));
        await Expect(Found).ToHaveTextAsync([name]);

        await SearchField.FillAsync("no tag has this name");
        await Expect(NothingFound).ToBeVisibleAsync();

        // The search and the selection are in the address
        await SearchField.FillAsync(name);
        await Found.ClickAsync();
        await Expect(EditForm.GetByLabel("Name:")).ToHaveValueAsync(name);
        await Page.ReloadAsync();
        await Expect(SearchField).ToHaveValueAsync(name);
        await Expect(Found).ToHaveAttributeAsync("aria-current", "true");
        await Expect(EditForm.GetByLabel("Aliases:")).ToHaveValueAsync(alias);
        await Page.GoBackAsync();
        await Expect(EditForm).ToHaveCountAsync(0);

        // An empty search doesn't cause errors
        await SearchField.FillAsync(string.Empty);
        await Expect(Page.GetByText("Search to find tags")).ToBeVisibleAsync();
        await Expect(Found).ToHaveCountAsync(0);
    }

    [Test]
    public async Task TagCanBeCreated()
    {
        var implied = UniqueTag("implied");
        var name = UniqueTag("Created");
        var alias = UniqueTag("Alias");
        var similarId = await CreateTagAsync($"{name} similar");
        var impliedId = await CreateTagAsync(implied);

        await OpenAsync("/tags");
        await Expect(CreateForm.GetByText("Create Tag", new() { Exact = true })).ToBeDisabledAsync();

        // Similar tags are shown while typing
        await CreateForm.GetByLabel("Name:").FillAsync(name);
        await Expect(Found).ToHaveTextAsync([$"{name} similar".ToLowerInvariant()]);
        await Expect(SearchField).ToHaveValueAsync(name.ToLowerInvariant());

        await CreateForm.GetByLabel("Category:").SelectOptionAsync(nameof(TagCategory.Action));
        await CreateForm.GetByLabel("Description:").FillAsync("First line\nSecond line");
        await CreateForm.GetByLabel("Aliases:").FillAsync($" {alias} \n\n{alias.ToUpperInvariant()}");
        await CreateForm.GetByLabel("Implies:").FillAsync(implied);
        await CreateForm.GetByText("Create Tag", new() { Exact = true }).ClickAsync();
        await Expect(Found).ToHaveCountAsync(2);

        foreach (var field in new[] { "Name:", "Description:", "Aliases:", "Implies:" })
            await Expect(CreateForm.GetByLabel(field)).ToHaveValueAsync(string.Empty);

        await Expect(CreateForm.GetByLabel("Category:"))
            .ToHaveValueAsync(nameof(TagCategory.DescribeCharacterObject));

        var tag = (await Server.Database.GetTagByNameAsync(name.ToLowerInvariant()))!;
        Assert.That(tag.Id, Is.Not.EqualTo(similarId));
        Assert.That(tag.Category, Is.EqualTo(TagCategory.Action));
        Assert.That(tag.Description, Is.EqualTo("First line\nSecond line"));
        Assert.That(await Server.Database.GetTagAliasesAsync(tag.Id), Is.EqualTo([alias.ToLowerInvariant()]));
        Assert.That((await Server.Database.GetTagImpliesAsync(tag.Id)).Select(t => t.Id), Is.EqualTo([impliedId]));
    }

    [Test]
    public async Task ProblemsAreFoundBeforeCreatingTag()
    {
        AllowBrowserErrors = true;
        var owner = UniqueTag("owner");
        var alias = UniqueTag("taken");
        var name = UniqueTag("failing");
        await Server.Database.CreateTagAliasAsync(await CreateTagAsync(owner), alias);

        await OpenAsync("/tags");
        await CreateForm.GetByLabel("Name:").FillAsync(name);
        await CreateForm.GetByLabel("Aliases:").FillAsync(alias);
        await CreateForm.GetByText("Create Tag", new() { Exact = true }).ClickAsync();
        await Expect(Dialog).ToContainTextAsync("Failed to create tag");
        await Expect(Dialog).ToContainTextAsync($"Alias '{alias}' is already used by tag '{owner}'.");
        await CloseErrorAsync();

        // Nothing typed is lost
        await Expect(CreateForm.GetByLabel("Name:")).ToHaveValueAsync(name);
        await CreateForm.GetByLabel("Aliases:").FillAsync(string.Empty);
        await CreateForm.GetByLabel("Implies:").FillAsync("not existing thing");
        await CreateForm.GetByText("Create Tag", new() { Exact = true }).ClickAsync();
        await Expect(Dialog).ToContainTextAsync("Could not parse implied tag 'not existing thing'.");
        await CloseErrorAsync();

        Assert.That(await Server.Database.SearchTagsWildcardAsync(name), Is.Empty);
    }

    [Test]
    public async Task TagCanBeEdited()
    {
        var name = UniqueTag("edited");
        var kept = UniqueTag("kept");
        var removed = UniqueTag("removed");
        var added = UniqueTag("added");
        var newName = UniqueTag("Renamed");
        var oldImplied = await CreateTagAsync(UniqueTag("old implied"));
        var newImpliedName = UniqueTag("new implied");
        var newImplied = await CreateTagAsync(newImpliedName);
        var id = await CreateTagAsync(name);
        await Server.Database.CreateTagAliasAsync(id, kept);
        await Server.Database.CreateTagAliasAsync(id, removed);
        await Server.Database.AddTagImplicationAsync(id, oldImplied);

        await OpenAsync($"/tags?search={Uri.EscapeDataString(name)}");
        await Found.ClickAsync();
        await Expect(EditForm.GetByLabel("Aliases:")).ToHaveValueAsync(new Regex(removed));
        await Expect(EditForm.GetByLabel("Implies:")).ToHaveValueAsync(new Regex("old implied"));
        await Expect(SaveButton).ToBeDisabledAsync();
        await SaveAllScreenshotsAsync("tags");
        await AssertNoHorizontalOverflowAsync();

        await EditForm.GetByLabel("Name:").FillAsync(newName);
        await EditForm.GetByLabel("Category:").SelectOptionAsync(nameof(TagCategory.Meta));
        await EditForm.GetByLabel("Description:").FillAsync("New description");
        await EditForm.GetByLabel("Aliases:").FillAsync($"{kept}\n{added}");
        await EditForm.GetByLabel("Implies:").FillAsync(newImpliedName);
        await SaveButton.ClickAsync();

        // Shows the names as they were saved
        await Expect(EditForm.GetByLabel("Name:")).ToHaveValueAsync(newName.ToLowerInvariant());
        await Expect(SaveButton).ToBeDisabledAsync();
        await Expect(EditForm.GetByRole(AriaRole.Alert)).ToHaveCountAsync(0);

        var tag = (await Server.Database.GetTagAsync(id))!;
        Assert.That(tag.Name, Is.EqualTo(newName.ToLowerInvariant()));
        Assert.That(tag.Category, Is.EqualTo(TagCategory.Meta));
        Assert.That(tag.Description, Is.EqualTo("New description"));
        Assert.That(await Server.Database.GetTagAliasesAsync(id), Is.EquivalentTo([kept, added]));
        Assert.That((await Server.Database.GetTagImpliesAsync(id)).Select(t => t.Id), Is.EqualTo([newImplied]));
    }

    [Test]
    public async Task TakenAliasPreventsAllChanges()
    {
        AllowBrowserErrors = true;
        var owner = UniqueTag("owner");
        var alias = UniqueTag("taken");
        var name = UniqueTag("unchanged");
        var id = await CreateTagAsync(name);
        await Server.Database.CreateTagAliasAsync(await CreateTagAsync(owner), alias);

        await OpenAsync($"/tags?selected={id}");
        await EditForm.GetByLabel("Name:").FillAsync(UniqueTag("changed"));
        await EditForm.GetByLabel("Aliases:").FillAsync(alias);
        await SaveButton.ClickAsync();
        await Expect(Dialog).ToContainTextAsync("Failed to save tag");
        await Expect(Dialog).ToContainTextAsync($"Alias '{alias}' is already used by tag '{owner}'.");
        await CloseErrorAsync();

        await Expect(EditForm.GetByLabel("Aliases:")).ToHaveValueAsync(alias);
        Assert.That((await Server.Database.GetTagAsync(id))!.Name, Is.EqualTo(name));
    }

    [Test]
    public async Task TagCanBeMerged()
    {
        AllowBrowserErrors = true;
        var name = UniqueTag("source");
        var target = UniqueTag("target");
        var id = await CreateTagAsync(name);
        var targetId = await CreateTagAsync(target);
        var alias = UniqueTag("moved");
        await Server.Database.CreateTagAliasAsync(id, alias);

        await OpenAsync($"/tags?search={Uri.EscapeDataString(name)}&selected={id}");
        var mergeButton = EditForm.GetByText("Merge Tag");
        var targetField = EditForm.GetByLabel("Target tag");

        // Canceling
        await EditForm.GetByText("Merge Into").ClickAsync();
        await Expect(mergeButton).ToBeDisabledAsync();
        await targetField.FillAsync(target);
        await EditForm.GetByText("Cancel").ClickAsync();
        await Expect(mergeButton).ToHaveCountAsync(0);
        Assert.That((await Server.Database.GetTagAsync(id))!.Name, Is.EqualTo(name));

        // Unknown target
        await EditForm.GetByText("Merge Into").ClickAsync();
        await Expect(targetField).ToHaveValueAsync(string.Empty);
        await targetField.FillAsync("no such tag");
        await mergeButton.ClickAsync();
        await Expect(Dialog).ToContainTextAsync("The target tag was not found.");
        await CloseErrorAsync();
        Assert.That((await Server.Database.GetTagAsync(id))!.Name, Is.EqualTo(name));

        // Suggestions for the target
        await targetField.FillAsync(target[..^1]);
        await Page.GetByRole(AriaRole.Option, new() { Name = target }).ClickAsync();
        await Expect(targetField).ToHaveValueAsync(target);
        await SaveScreenshotAsync("merge");
        await mergeButton.ClickAsync();
        await Expect(EditForm).ToHaveCountAsync(0);
        await Expect(NothingFound).ToBeVisibleAsync();
        await Expect(Page).Not.ToHaveURLAsync(new Regex("selected="));

        Assert.That(await Server.Database.SearchTagsWildcardAsync(name), Is.Empty);
        Assert.That(await Server.Database.GetTagAliasesAsync(targetId), Is.EqualTo([alias]));
    }

    [Test]
    public async Task NewTagIsFilledFromAddress()
    {
        var name = UniqueTag("From & address?");
        var similar = $"{name} 2".ToLowerInvariant();
        await CreateTagAsync(similar);

        await OpenAsync($"/tags?new={Uri.EscapeDataString(name)}");
        await Expect(CreateForm.GetByLabel("Name:")).ToHaveValueAsync(name);
        await Expect(SearchField).ToHaveValueAsync(name.ToLowerInvariant());
        await Expect(Found).ToHaveTextAsync([similar]);

        // Looking at an existing tag doesn't lose the name
        await Found.ClickAsync();
        await Expect(EditForm.GetByLabel("Name:")).ToHaveValueAsync(similar);
        await Expect(CreateForm.GetByLabel("Name:")).ToHaveValueAsync(name);
        await Page.GoBackAsync();
        await Expect(EditForm).ToHaveCountAsync(0);

        await CreateForm.GetByText("Create Tag", new() { Exact = true }).ClickAsync();
        await Expect(Found).ToHaveTextAsync([name.ToLowerInvariant(), similar]);
        await Expect(CreateForm.GetByLabel("Name:")).ToHaveValueAsync(string.Empty);
        await Expect(Page).Not.ToHaveURLAsync(new Regex("new="));
        await Page.ReloadAsync();
        await Expect(Found).ToHaveCountAsync(2);
        await Expect(CreateForm.GetByLabel("Name:")).ToHaveValueAsync(string.Empty);
    }

    [Test]
    public async Task UpdatesDoNotOverwriteUnsavedChanges()
    {
        var name = UniqueTag("live");
        var id = await CreateTagAsync(name);

        await OpenAsync($"/tags?search={Uri.EscapeDataString(name)}&selected={id}");
        await WaitForConnectionAsync();
        var description = EditForm.GetByLabel("Description:");
        await Expect(EditForm.GetByLabel("Name:")).ToHaveValueAsync(name);

        // Without changes the newest data is shown
        await Server.Database.UpdateTagAsync(id, null, "From elsewhere", null, null);
        await Expect(description).ToHaveValueAsync("From elsewhere");

        await description.FillAsync("Mine");
        await CreateForm.GetByLabel("Description:").FillAsync("New tag");
        await Server.Database.UpdateTagAsync(id, $"{name} changed", "Newer", null, null);
        await Expect(EditForm.GetByRole(AriaRole.Alert)).ToContainTextAsync("changed elsewhere");
        await Expect(Found).ToHaveTextAsync([$"{name} changed"]);
        await Expect(description).ToHaveValueAsync("Mine");
        await Expect(EditForm.GetByLabel("Name:")).ToHaveValueAsync(name);
        await Expect(CreateForm.GetByLabel("Description:")).ToHaveValueAsync("New tag");

        await EditForm.GetByText("Discard mine").ClickAsync();
        await Expect(description).ToHaveValueAsync("Newer");
        await Expect(EditForm.GetByRole(AriaRole.Alert)).ToHaveCountAsync(0);

        await Server.Database.DeleteTagAsync(id);
        await Expect(EditForm).ToContainTextAsync("This doesn't exist anymore");
        await Expect(Found).ToHaveCountAsync(0);
    }

    /// <summary>
    ///   The order is the same as in the desktop app
    /// </summary>
    [Test]
    public async Task CreatingIsAboveEditing()
    {
        var name = UniqueTag("ordered");
        await CreateTagAsync(name);
        await Server.Database.CreateTagModifierAsync(name);
        await Server.Database.CreateTagSuperAliasAsync($"{name} alias", name);
        await OpenAsync("/tags");

        foreach (var (tab, title) in new[]
                 {
                     ("Tags", "Tag"),
                     ("Super Aliases", "Super Alias"),
                     ("Modifiers", "Modifier"),
                 })
        {
            await Page.GetByRole(AriaRole.Link, new() { Name = tab, Exact = true }).Last.ClickAsync();
            await SearchField.FillAsync(name);
            await Found.First.ClickAsync();
            await Expect(Page.Locator(".form-card").Filter(new() { Visible = true }).Locator("h2"))
                .ToHaveTextAsync([$"Create New {title}", $"Edit {title}"]);
            await SaveAllScreenshotsAsync($"order-{title.Replace(' ', '-')}");
        }
    }

    [Test]
    public async Task ModifiersCanBeManaged()
    {
        var name = UniqueTag("Modifier");
        var savedName = name.ToLowerInvariant();
        var other = UniqueTag("other");
        await Server.Database.CreateTagModifierAsync(other);

        await OpenAsync("/tags");
        await Page.GetByRole(AriaRole.Link, new() { Name = "Modifiers" }).ClickAsync();
        await WaitForConnectionAsync();
        await Expect(Found.GetByText(other)).ToBeVisibleAsync();
        await CreateForm.GetByLabel("Name:").FillAsync(name);
        await CreateForm.GetByLabel("Description:").FillAsync("Describes");
        await CreateForm.GetByText("Create Modifier").ClickAsync();
        await Expect(CreateForm.GetByLabel("Name:")).ToHaveValueAsync(string.Empty);

        await SearchField.FillAsync(savedName);
        await Expect(Found).ToHaveTextAsync([savedName]);
        await Found.ClickAsync();
        await Expect(EditForm.GetByLabel("Description:")).ToHaveValueAsync("Describes");
        await SaveAllScreenshotsAsync("modifiers");
        await AssertNoHorizontalOverflowAsync();

        await EditForm.GetByLabel("Name:").FillAsync($"{name} 2");
        await EditForm.GetByLabel("Description:").FillAsync("Changed");
        await SaveButton.ClickAsync();
        await Expect(Found).ToHaveTextAsync([$"{savedName} 2"]);
        await Expect(EditForm.GetByLabel("Name:")).ToHaveValueAsync($"{savedName} 2");
        await Expect(SaveButton).ToBeDisabledAsync();

        var modifier = (await Server.Database.GetAllTagModifiersAsync()).Single(m => m.Name == $"{savedName} 2");
        Assert.That(modifier.Description, Is.EqualTo("Changed"));

        // Updates from elsewhere
        await EditForm.GetByLabel("Description:").FillAsync("Mine");
        await Server.Database.UpdateTagModifierAsync(modifier.Id, $"{savedName} 3", null);
        await Expect(Found).ToHaveTextAsync([$"{savedName} 3"]);
        await Expect(EditForm.GetByRole(AriaRole.Alert)).ToContainTextAsync("changed elsewhere");
        await Expect(EditForm.GetByLabel("Description:")).ToHaveValueAsync("Mine");
    }

    [Test]
    public async Task SuperAliasesCanBeManaged()
    {
        AllowBrowserErrors = true;
        var tag = UniqueTag("expanded");
        var alias = UniqueTag("Super/..");
        var savedAlias = alias.ToLowerInvariant();
        await CreateTagAsync(tag);

        await OpenAsync("/tags?tab=super-aliases");
        await WaitForConnectionAsync();
        await CreateForm.GetByLabel("Alias:").FillAsync(alias);
        await CreateForm.GetByLabel("Expands to:").FillAsync("not existing thing");
        await CreateForm.GetByText("Create Super Alias").ClickAsync();
        await Expect(Dialog).ToContainTextAsync("Failed to create tag super alias");
        await Expect(Dialog).ToContainTextAsync("could not be parsed as a tag");
        await CloseErrorAsync();
        await CreateForm.GetByLabel("Expands to:").FillAsync(tag);
        await CreateForm.GetByText("Create Super Alias").ClickAsync();
        await Expect(CreateForm.GetByLabel("Alias:")).ToHaveValueAsync(string.Empty);

        await SearchField.FillAsync(savedAlias);
        await Expect(Found).ToHaveTextAsync([savedAlias]);
        await Found.ClickAsync();
        await Expect(EditForm.GetByLabel("Expands to:")).ToHaveValueAsync(tag);
        await SaveAllScreenshotsAsync("super-aliases");
        await AssertNoHorizontalOverflowAsync();

        // Changing the text of the alias also changes what identifies it
        await EditForm.GetByLabel("Alias:").FillAsync($"{alias} 2");
        await SaveButton.ClickAsync();
        await Expect(EditForm).ToHaveCountAsync(0);
        await Expect(Found).ToHaveTextAsync([$"{savedAlias} 2"]);
        await Expect(Page).Not.ToHaveURLAsync(new Regex("selected="));

        var saved = (await Server.Database.GetAllTagSuperAliasesAsync()).Single(a => a.Alias.StartsWith(savedAlias));
        Assert.That(saved.Alias, Is.EqualTo($"{savedAlias} 2"));
        Assert.That(saved.Expanded, Is.EqualTo(tag));
    }

    [Test]
    public async Task ChangingTabsKeepsEverything()
    {
        var name = UniqueTag("tab");
        await CreateTagAsync(name);

        await OpenAsync("/tags");
        await SearchField.FillAsync(name);
        await Found.ClickAsync();
        await EditForm.GetByLabel("Description:").FillAsync("Unsaved");
        await CreateForm.GetByLabel("Aliases:").FillAsync("typed");

        await Page.GetByRole(AriaRole.Link, new() { Name = "Super Aliases" }).ClickAsync();
        await Expect(SearchField).ToHaveValueAsync(string.Empty);
        await SearchField.FillAsync("something");
        await Page.GetByRole(AriaRole.Navigation, new() { Name = "Tag manager" })
            .GetByRole(AriaRole.Link, new() { Name = "Tags" }).ClickAsync();

        await Expect(SearchField).ToHaveValueAsync(name);
        await Expect(EditForm.GetByLabel("Description:")).ToHaveValueAsync("Unsaved");
        await Expect(CreateForm.GetByLabel("Aliases:")).ToHaveValueAsync("typed");

        // Unreported text doesn't bring the user back to this page
        await SearchField.FillAsync("leaving");
        await Page.GetByRole(AriaRole.Link, new() { Name = "About" }).ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex("/about$"));
        await Task.Delay(500);
        await Expect(Page).ToHaveURLAsync(new Regex("/about$"));
    }

    private static string UniqueTag(string start)
    {
        return TestData.UniqueName(start);
    }

    private Task<long> CreateTagAsync(string name)
    {
        return Server.Database.CreateTagAsync(name, TagCategory.DescribeCharacterObject);
    }

    private async Task CloseErrorAsync()
    {
        await Dialog.GetByText("OK", new() { Exact = true }).ClickAsync();
        await Expect(Dialog).ToHaveCountAsync(0);
    }
}
