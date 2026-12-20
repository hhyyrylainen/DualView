using Backend.Models;
using Backend.Services;
using DualView.Shared.Models.DTO;
using DualView.Shared.Models.Enums;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace Backend.Tests.Services;

public class MissingTagServiceTests
{
    [Fact]
    public async Task AliasUpdates_WaitForPendingTagApplication()
    {
        var database = Substitute.For<IDatabaseService>();
        var parser = Substitute.For<ITagParser>();
        var appEvents = Substitute.For<IAppEvents>();
        var notifier = Substitute.For<IEntityUpdateNotifier>();
        var applicationStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finishApplication = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondUpdateStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var updatesCompleted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int updateCount = 0;
        database.GetTagAsync(1).Returns(_ =>
        {
            if (Interlocked.Increment(ref updateCount) == 2)
                secondUpdateStarted.TrySetResult();

            return Task.FromResult<Tag?>(new Tag("real tag", TagCategory.DescribeCharacterObject) { Id = 1 });
        });
        database.GetTagAliasesAsync(1).Returns(Task.FromResult(new List<string> { "alias", }));
        parser.ParseTag(Arg.Any<string>()).Returns(Task.FromResult<AppliedTag?>(new AppliedTag(1)));
        database.AddParsedAppliedTagsToMediaAsync(Arg.Any<List<long>>(), Arg.Any<List<AppliedTagDTO>>())
            .Returns(async _ =>
            {
                applicationStarted.TrySetResult();
                await finishApplication.Task;
            });
        notifier.NotifyMissingTagsUpdated().Returns(_ =>
        {
            if (Volatile.Read(ref updateCount) == 1)
                updatesCompleted.TrySetResult();

            return Task.CompletedTask;
        });

        using var provider = new ServiceCollection()
            .AddSingleton(database)
            .AddSingleton(parser)
            .AddSingleton(notifier)
            .BuildServiceProvider();
        using var service = new MissingTagService(provider.GetRequiredService<IServiceScopeFactory>(), appEvents,
            Substitute.For<ILogger<MissingTagService>>());
        await service.ReportTagAsync("alias", MissingTagTarget.MediaFile, 10);

        appEvents.TagUpdated += Raise.Event<IAppEvents.TagUpdatedEventHandler>(1L);
        await applicationStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        appEvents.TagUpdated += Raise.Event<IAppEvents.TagUpdatedEventHandler>(1L);

        try
        {
            var delay = Task.Delay(150, TestContext.Current.CancellationToken);
            Assert.Same(delay, await Task.WhenAny(secondUpdateStarted.Task, delay));
        }
        finally
        {
            finishApplication.TrySetResult();
        }

        await updatesCompleted.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        await secondUpdateStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Empty(await service.GetMissingTagsAsync());
        await database.Received(1)
            .AddParsedAppliedTagsToMediaAsync(Arg.Any<List<long>>(), Arg.Any<List<AppliedTagDTO>>());
    }

    [Theory]
    [InlineData("alice (alice in wonderland)", "alice in wonderland")]
    [InlineData("  alice  ( alice in wonderland )  ", "alice in wonderland")]
    [InlineData("alice (alice in wonderland (2010))", "alice in wonderland (2010)")]
    [InlineData("alice (cosplay) (alice in wonderland)", "alice in wonderland")]
    public void ParseCharacterSeriesName_ReturnsSeries(string tag, string expectedSeries)
    {
        Assert.Equal(expectedSeries, MissingTagService.ParseCharacterSeriesName(tag));
    }

    [Theory]
    [InlineData("alice")]
    [InlineData("alice (alice in wonderland")]
    [InlineData("alice alice in wonderland)")]
    [InlineData("(alice in wonderland)")]
    [InlineData("alice ()")]
    [InlineData("alice (  )")]
    public void ParseCharacterSeriesName_RejectsInvalidFormat(string tag)
    {
        Assert.Throws<ArgumentException>(() => MissingTagService.ParseCharacterSeriesName(tag));
    }

    [Fact]
    public async Task QuickCreateArtist_CreatesMetaTagWithArtistDescription()
    {
        var database = Substitute.For<IDatabaseService>();
        using var provider = new ServiceCollection().AddSingleton(database).BuildServiceProvider();
        using var service = new MissingTagService(provider.GetRequiredService<IServiceScopeFactory>(),
            Substitute.For<IAppEvents>(), Substitute.For<ILogger<MissingTagService>>());

        await service.QuickCreateTagAsync("some artist", QuickTagType.Artist);

        await database.Received(1).CreateTagWithDetailsAsync("some artist", TagCategory.Meta, "artist",
            Arg.Is<IReadOnlyCollection<long>>(ids => ids.Count == 0));
    }

    [Fact]
    public async Task QuickCreateCharacter_ImpliesSeriesTag()
    {
        var database = Substitute.For<IDatabaseService>();
        database.GetTagByNameOrAliasAsync("alice in wonderland").Returns(Task.FromResult<Tag?>(
            new Tag("alice in wonderland", TagCategory.SeriesUniverse) { Id = 42 }));
        using var provider = new ServiceCollection().AddSingleton(database).BuildServiceProvider();
        using var service = new MissingTagService(provider.GetRequiredService<IServiceScopeFactory>(),
            Substitute.For<IAppEvents>(), Substitute.For<ILogger<MissingTagService>>());

        await service.QuickCreateTagAsync("alice (alice in wonderland)", QuickTagType.Character);

        await database.Received(1).CreateTagWithDetailsAsync("alice (alice in wonderland)",
            TagCategory.CharacterPerson, null, Arg.Is<IReadOnlyCollection<long>>(ids => ids.Single() == 42));
    }

    [Fact]
    public async Task QuickCreateCharacter_FailsWhenSeriesIsMissing()
    {
        var database = Substitute.For<IDatabaseService>();
        database.GetTagByNameOrAliasAsync(Arg.Any<string>()).Returns(Task.FromResult<Tag?>(null));
        using var provider = new ServiceCollection().AddSingleton(database).BuildServiceProvider();
        using var service = new MissingTagService(provider.GetRequiredService<IServiceScopeFactory>(),
            Substitute.For<IAppEvents>(), Substitute.For<ILogger<MissingTagService>>());

        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.QuickCreateTagAsync("alice (alice in wonderland)", QuickTagType.Character));

        await database.DidNotReceiveWithAnyArgs()
            .CreateTagWithDetailsAsync(null!, default, null, null!);
    }
}
