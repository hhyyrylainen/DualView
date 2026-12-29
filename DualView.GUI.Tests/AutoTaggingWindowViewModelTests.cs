using System.Collections.Concurrent;
using DualView.GUI.Services;
using DualView.GUI.ViewModels;
using DualView.Shared.Models;
using DualView.Shared.Models.DTO;
using DualView.Shared.Models.Enums;
using DualView.Shared.Requests;
using DualView.Shared.Responses;
using DualView.Shared.Services;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace DualView.GUI.Tests;

public class AutoTaggingWindowViewModelTests
{
    [Fact]
    public async Task TagAllMissing_LimitsConcurrentExternalJobsToTwoAndPollsToCompletion()
    {
        var database = CreateConfiguredDatabase(
            [
                new MediaFileDTO("img1.png", "h1") { Id = 1, MediaType = MediaType.Png, },
                new MediaFileDTO("img2.png", "h2") { Id = 2, MediaType = MediaType.Png, },
                new MediaFileDTO("img3.png", "h3") { Id = 3, MediaType = MediaType.Png, },
                new MediaFileDTO("img4.png", "h4") { Id = 4, MediaType = MediaType.Png, },
            ],
            new Dictionary<long, List<AppliedTagDTO>>
            {
                [1] = [],
                [2] = [CreateTagDto(10, "already tagged"),],
                [3] = [],
                [4] = [],
            });

        var inFlight = 0;
        var maxObservedInFlight = 0;
        var pollCounts = new ConcurrentDictionary<string, int>();
        var submittedMediaIds = new ConcurrentBag<long>();

        var backendApi = Substitute.For<IBackendAPI>();
        backendApi.SubmitAutoTagJobAsync(Arg.Any<AutoTagSubmitRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var req = call.Arg<AutoTagSubmitRequest>();
                submittedMediaIds.Add(req.MediaId);
                var current = Interlocked.Increment(ref inFlight);
                UpdateMax(ref maxObservedInFlight, current);

                return Task.FromResult(new AutoTagJobSubmissionResponse
                {
                    JobId = $"job-{req.MediaId}",
                    Status = "Pending",
                    CreatedAt = DateTime.UtcNow,
                });
            });

        backendApi.GetAutoTagJobStatusAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var jobId = call.Arg<string>();
                var count = pollCounts.AddOrUpdate(jobId, 1, (_, prev) => prev + 1);
                if (count < 2)
                {
                    return Task.FromResult(new AutoTagJobStatusResponse
                    {
                        JobId = jobId,
                        Status = "Running",
                        IsCompleted = false,
                        IsFailed = false,
                    });
                }

                Interlocked.Decrement(ref inFlight);
                return Task.FromResult(new AutoTagJobStatusResponse
                {
                    JobId = jobId,
                    Status = "Completed",
                    IsCompleted = true,
                    IsFailed = false,
                    ParsedTags = [CreateTagDto(100, "sunset"),],
                    UnparseableTags = jobId == "job-3" ? ["mystery blob",] : [],
                });
            });

        using var vm = CreateViewModel(database, backendApi);
        vm.PollInterval = TimeSpan.FromMilliseconds(20);

        await vm.InitializeForCollectionAsync(10, "Test Collection");
        Assert.Equal(4, vm.VisibleItems.Count);
        Assert.Equal(3, vm.UntaggedSupportedImageCount);

        vm.TagAllMissing();

        await WaitUntilAsync(() => !vm.IsTaggingActive && vm.TotalPendingTagCount == 3);

        // Strictly no more than 2 pending external API jobs at once
        Assert.True(maxObservedInFlight <= AutoTaggingWindowViewModel.MaxConcurrentJobs,
            $"Observed {maxObservedInFlight} concurrent jobs, expected at most {AutoTaggingWindowViewModel.MaxConcurrentJobs}");
        Assert.Equal(2, maxObservedInFlight);

        // Only the 3 untagged images (1, 3, 4) were sent; already-tagged image 2 was skipped
        Assert.Equal([1L, 3L, 4L,], submittedMediaIds.OrderBy(id => id).ToList());
        Assert.Single(vm.Warnings);
        Assert.Equal("mystery blob", vm.Warnings[0].RawTag);
        Assert.True(vm.IsWarningsPanelOpen);
    }

    [Fact]
    public async Task TagNextUntagged_TagsOneUntaggedImageAtATime()
    {
        var database = CreateConfiguredDatabase(
            [
                new MediaFileDTO("img1.png", "h1") { Id = 1, MediaType = MediaType.Png, },
                new MediaFileDTO("img2.png", "h2") { Id = 2, MediaType = MediaType.Png, },
            ],
            new Dictionary<long, List<AppliedTagDTO>>
            {
                [1] = [],
                [2] = [],
            });

        var submitted = new List<long>();
        var backendApi = Substitute.For<IBackendAPI>();
        backendApi.SubmitAutoTagJobAsync(Arg.Any<AutoTagSubmitRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var req = call.Arg<AutoTagSubmitRequest>();
                submitted.Add(req.MediaId);
                return Task.FromResult(new AutoTagJobSubmissionResponse { JobId = $"job-{req.MediaId}", Status = "Pending", });
            });
        backendApi.GetAutoTagJobStatusAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult(new AutoTagJobStatusResponse
            {
                JobId = call.Arg<string>(),
                Status = "Completed",
                IsCompleted = true,
                ParsedTags = [CreateTagDto(1, "sky"),],
            }));

        using var vm = CreateViewModel(database, backendApi);
        vm.PollInterval = TimeSpan.FromMilliseconds(10);

        await vm.InitializeForCollectionAsync(1, "Coll");

        vm.TagNextUntagged();
        await WaitUntilAsync(() => !vm.IsTaggingActive && vm.VisibleItems[0].PendingTags.Count == 1);
        Assert.Equal([1L,], submitted);
        Assert.Empty(vm.VisibleItems[1].PendingTags);

        vm.TagNextUntagged();
        await WaitUntilAsync(() => !vm.IsTaggingActive && vm.VisibleItems[1].PendingTags.Count == 1);
        Assert.Equal([1L, 2L,], submitted);
    }

    [Fact]
    public async Task TagAll_SendsExistingTags_AllowsRejectingManualAddAndApplying()
    {
        var existingTag = CreateTagDto(1, "cat");
        var manualTag = CreateTagDto(3, "fluffy");

        var database = CreateConfiguredDatabase(
            [new MediaFileDTO("cat.png", "h1") { Id = 5, MediaType = MediaType.Png, },],
            new Dictionary<long, List<AppliedTagDTO>>
            {
                [5] = [existingTag,],
            });
        database.ParseTagAsync("fluffy").Returns(manualTag);

        AutoTagSubmitRequest? capturedRequest = null;
        var backendApi = Substitute.For<IBackendAPI>();
        backendApi.SubmitAutoTagJobAsync(Arg.Any<AutoTagSubmitRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                capturedRequest = call.Arg<AutoTagSubmitRequest>();
                return Task.FromResult(new AutoTagJobSubmissionResponse { JobId = "job-5", Status = "Pending", });
            });
        backendApi.GetAutoTagJobStatusAsync("job-5", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new AutoTagJobStatusResponse
            {
                JobId = "job-5",
                Status = "Completed",
                IsCompleted = true,
                ParsedTags =
                [
                    CreateTagDto(1, "cat"), // duplicate of existing - should not be added to pending
                    CreateTagDto(2, "indoor"),
                    CreateTagDto(4, "wrong suggestion"),
                ],
            }));

        var appliedCallbackCount = 0;
        using var vm = CreateViewModel(database, backendApi);
        vm.PollInterval = TimeSpan.FromMilliseconds(10);

        await vm.InitializeForCollectionAsync(1, "Cats", () => ++appliedCallbackCount);

        vm.TagAll();
        await WaitUntilAsync(() => !vm.IsTaggingActive && vm.VisibleItems[0].State == AutoTagItemState.Completed);

        Assert.NotNull(capturedRequest);
        Assert.Equal(["cat",], capturedRequest.ExistingTags);

        var item = vm.VisibleItems[0];
        Assert.Equal(["cat",], item.ExistingTags.Select(t => t.Text).ToList());
        Assert.Equal(["indoor", "wrong suggestion",], item.PendingTags.Select(t => t.Text).ToList());

        // Reject incorrect AI suggestion
        item.PendingTags.Single(t => t.Text == "wrong suggestion").Remove();
        Assert.Equal(["indoor",], item.PendingTags.Select(t => t.Text).ToList());

        // Manually add a tag
        await item.AddManualTagAsync("fluffy");
        Assert.Equal(["indoor", "fluffy",], item.PendingTags.Select(t => t.Text).ToList());

        // Apply pending tags
        await vm.ApplyPendingTagsAsync();

        await database.Received(1).AddParsedAppliedTagsToMediaAsync(
            Arg.Is<List<long>>(ids => ids.SequenceEqual(new[] { 5L, })),
            Arg.Is<List<AppliedTagDTO>>(tags => tags.Select(t => t.Tag!.Name).SequenceEqual(new[] { "indoor", "fluffy", })));

        Assert.Empty(item.PendingTags);
        Assert.Equal(["cat", "fluffy", "indoor",], item.ExistingTags.Select(t => t.Text).ToList());
        Assert.Equal(1, appliedCallbackCount);
    }

    private static IClientDatabaseService CreateConfiguredDatabase(List<MediaFileDTO> media,
        Dictionary<long, List<AppliedTagDTO>> tagsByMedia)
    {
        var database = Substitute.For<IClientDatabaseService>();
        database.GetAppSettingsAsync().Returns(new DualViewSettings
        {
            AIRunManagerUrl = "http://localhost:5000",
            AIRunManagerAccessKey = "test-key",
            AIRunManagerImageTaggingPrompt = "Return tags only.",
        });
        database.GetCollectionAsync(Arg.Any<long>()).Returns(new CollectionDTO("Test Collection") { Id = 1, });
        database.GetCollectionContents(Arg.Any<long>()).Returns(media);
        database.GetCollectionMediaAppliedTagsAsync(Arg.Any<long>()).Returns(tagsByMedia);
        return database;
    }

    private static AutoTaggingWindowViewModel CreateViewModel(IClientDatabaseService database, IBackendAPI backendApi)
    {
        return new AutoTaggingWindowViewModel(
            Substitute.For<ILogger<AutoTaggingWindowViewModel>>(),
            database,
            backendApi,
            Substitute.For<IWindowService>(),
            Substitute.For<ISignalRService>(),
            Substitute.For<IServiceProvider>());
    }

    private static AppliedTagDTO CreateTagDto(long id, string name)
    {
        return new AppliedTagDTO(id, id)
        {
            Tag = new TagDTO(name) { Id = id, },
        };
    }

    private static void UpdateMax(ref int target, int candidate)
    {
        int current;
        while ((current = Volatile.Read(ref target)) < candidate)
        {
            if (Interlocked.CompareExchange(ref target, candidate, current) == current)
                break;
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 5000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException("Timed out waiting for condition");

            await Task.Delay(15);
        }
    }
}
