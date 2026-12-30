using DualView.GUI.Services;
using DualView.GUI.ViewModels;
using DualView.Shared.Models.DTO;
using DualView.Shared.Services;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace DualView.GUI.Tests;

public class TagManagerWindowViewModelTests
{
    [Fact]
    public async Task ClearingSearchString_ClearsFoundTagsWithoutQueryingServer()
    {
        var database = CreateDatabase();
        database.SearchTagsWildcardAsync("apple")
            .Returns(Task.FromResult(new List<TagDTO> { new("apple") { Id = 1, }, }));

        var viewModel = CreateViewModel(database);

        viewModel.SearchString = "apple";
        await viewModel.UpdateSearch();

        Assert.Single(viewModel.FoundTags);

        viewModel.SearchString = "";

        Assert.Empty(viewModel.FoundTags);
        await Task.Delay(400, TestContext.Current.CancellationToken);
        await database.DidNotReceive().SearchTagsWildcardAsync(Arg.Is<string>(s => string.IsNullOrWhiteSpace(s)));
    }

    [Fact]
    public async Task UpdateSearch_WithWhitespaceSearchString_ClearsFoundTagsWithoutQueryingServer()
    {
        var database = CreateDatabase();
        database.SearchTagsWildcardAsync("cat")
            .Returns(Task.FromResult(new List<TagDTO> { new("cat") { Id = 2, }, }));

        var viewModel = CreateViewModel(database);

        viewModel.SearchString = "cat";
        await viewModel.UpdateSearch();
        Assert.Single(viewModel.FoundTags);

        viewModel.SearchString = "   ";
        await viewModel.UpdateSearch();

        Assert.Empty(viewModel.FoundTags);
        await database.DidNotReceive().SearchTagsWildcardAsync(Arg.Is<string>(s => string.IsNullOrWhiteSpace(s)));
    }

    [Fact]
    public async Task ClearingSearchString_WhileSearchIsInFlight_DiscardsStaleResults()
    {
        var database = CreateDatabase();
        var inFlightSearch = new TaskCompletionSource<List<TagDTO>>(TaskCreationOptions.RunContinuationsAsynchronously);
        database.SearchTagsWildcardAsync("slow").Returns(inFlightSearch.Task);

        var viewModel = CreateViewModel(database);
        viewModel.SearchString = "slow";

        var searchTask = viewModel.UpdateSearch();

        viewModel.SearchString = "";
        inFlightSearch.SetResult([new TagDTO("slow") { Id = 3, },]);
        await searchTask;

        Assert.Empty(viewModel.FoundTags);
    }

    private static IClientDatabaseService CreateDatabase()
    {
        var database = Substitute.For<IClientDatabaseService>();
        database.GetAllTagModifiersAsync().Returns(Task.FromResult(new List<TagModifierDTO>()));
        database.GetAllTagSuperAliasesAsync().Returns(Task.FromResult(new List<TagSuperAliasDTO>()));
        return database;
    }

    private static TagManagerWindowViewModel CreateViewModel(IClientDatabaseService database)
    {
        return new TagManagerWindowViewModel(
            Substitute.For<ILogger<TagManagerWindowViewModel>>(),
            database,
            Substitute.For<IWindowService>());
    }
}
