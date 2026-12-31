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
        Assert.Null(capturedRequest.ExistingTags);
        Assert.Equal(
            "Return tags only.\nThis image is part of collection 'Test Collection' where the name may give clues as to the content. Already known tags on the image are: cat",
            capturedRequest.CustomPrompt);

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

    [Fact]
    public async Task Pagination_ShowsPageSlice_WhileTagAllMissingAndApplyCoverAllPages()
    {
        var media = Enumerable.Range(1, 65)
            .Select(i => new MediaFileDTO($"img_{i}.png", $"h{i}") { Id = i, MediaType = MediaType.Png, })
            .ToList();

        // Only images 1, 30 (page 2), and 60 (page 3) are untagged
        var untaggedIds = new HashSet<long> { 1, 30, 60, };
        var tagsByMedia = media.ToDictionary(
            m => m.Id,
            m => untaggedIds.Contains(m.Id)
                ? new List<AppliedTagDTO>()
                : new List<AppliedTagDTO> { CreateTagDto(10, "existing"), });

        var database = CreateConfiguredDatabase(media, tagsByMedia);
        var submittedIds = new ConcurrentBag<long>();

        var backendApi = Substitute.For<IBackendAPI>();
        backendApi.SubmitAutoTagJobAsync(Arg.Any<AutoTagSubmitRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var req = call.Arg<AutoTagSubmitRequest>();
                submittedIds.Add(req.MediaId);
                return Task.FromResult(new AutoTagJobSubmissionResponse { JobId = $"job-{req.MediaId}", Status = "Pending", });
            });
        backendApi.GetAutoTagJobStatusAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult(new AutoTagJobStatusResponse
            {
                JobId = call.Arg<string>(),
                Status = "Completed",
                IsCompleted = true,
                ParsedTags = [CreateTagDto(99, "detected"),],
            }));

        using var vm = CreateViewModel(database, backendApi);
        vm.PollInterval = TimeSpan.FromMilliseconds(10);

        await vm.InitializeForCollectionAsync(1, "Big Collection");

        Assert.Equal(65, vm.TotalItemCount);
        Assert.Equal(25, vm.VisibleItems.Count);
        Assert.Equal(1, vm.CurrentPage);
        Assert.Equal(3, vm.TotalPages);
        Assert.Equal(3, vm.UntaggedSupportedImageCount);

        // Navigate across pages and verify slice counts
        vm.GoToNextPage();
        Assert.Equal(2, vm.CurrentPage);
        Assert.Equal(25, vm.VisibleItems.Count);
        Assert.Equal(26, vm.VisibleItems[0].MediaId);

        vm.GoToLastPage();
        Assert.Equal(3, vm.CurrentPage);
        Assert.Equal(15, vm.VisibleItems.Count);
        Assert.Equal(51, vm.VisibleItems[0].MediaId);

        vm.GoToFirstPage();
        Assert.Equal(1, vm.CurrentPage);

        // TagAllMissing from page 1 must tag untagged images across all 3 pages
        vm.TagAllMissing();
        await WaitUntilAsync(() => !vm.IsTaggingActive && vm.TotalPendingTagCount == 3);

        Assert.Equal([1L, 30L, 60L,], submittedIds.OrderBy(id => id).ToList());

        // Track collection-change events on VisibleItems during Apply in All mode: no rebuild should happen
        var visibleItemsResetCount = 0;
        vm.VisibleItems.CollectionChanged += (_, _) => ++visibleItemsResetCount;

        await vm.ApplyPendingTagsAsync();

        Assert.Equal(0, visibleItemsResetCount);
        Assert.Equal(0, vm.TotalPendingTagCount);
        Assert.Equal(0, vm.UntaggedSupportedImageCount);
        await database.Received(3)
            .AddParsedAppliedTagsToMediaAsync(Arg.Any<List<long>>(), Arg.Any<List<AppliedTagDTO>>());
    }

    [Fact]
    public async Task TagNextUntagged_NavigatesToPageContainingTargetImage()
    {
        var media = Enumerable.Range(1, 30)
            .Select(i => new MediaFileDTO($"img_{i}.png", $"h{i}") { Id = i, MediaType = MediaType.Png, })
            .ToList();

        // All 25 items on page 1 have tags; item 28 on page 2 is the first untagged image
        var tagsByMedia = media.ToDictionary(
            m => m.Id,
            m => m.Id == 28
                ? new List<AppliedTagDTO>()
                : new List<AppliedTagDTO> { CreateTagDto(10, "tagged"), });

        var database = CreateConfiguredDatabase(media, tagsByMedia);
        var backendApi = Substitute.For<IBackendAPI>();
        backendApi.SubmitAutoTagJobAsync(Arg.Any<AutoTagSubmitRequest>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new AutoTagJobSubmissionResponse { JobId = "job-28", Status = "Pending", }));
        backendApi.GetAutoTagJobStatusAsync("job-28", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new AutoTagJobStatusResponse
            {
                JobId = "job-28",
                Status = "Completed",
                IsCompleted = true,
                ParsedTags = [CreateTagDto(20, "new tag"),],
            }));

        using var vm = CreateViewModel(database, backendApi);
        vm.PollInterval = TimeSpan.FromMilliseconds(10);

        await vm.InitializeForCollectionAsync(1, "Paged");
        Assert.Equal(1, vm.CurrentPage);

        vm.TagNextUntagged();
        await WaitUntilAsync(() => !vm.IsTaggingActive && vm.TotalPendingTagCount == 1);

        Assert.Equal(2, vm.CurrentPage);
        Assert.Contains(vm.VisibleItems, item => item.MediaId == 28 && item.PendingTags.Count == 1);
    }

    [Fact]
    public async Task CreatingTag_AutomaticallyAppliesUnparseableTagAndClearsWarning()
    {
        var database = CreateConfiguredDatabase(
            [
                new MediaFileDTO("sword1.png", "h1") { Id = 1, MediaType = MediaType.Png, },
                new MediaFileDTO("sword2.png", "h2") { Id = 2, MediaType = MediaType.Png, },
            ],
            new Dictionary<long, List<AppliedTagDTO>>
            {
                [1] = [],
                [2] = [],
            });

        var signalR = Substitute.For<ISignalRService>();
        var backendApi = Substitute.For<IBackendAPI>();
        backendApi.SubmitAutoTagJobAsync(Arg.Any<AutoTagSubmitRequest>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult(new AutoTagJobSubmissionResponse
            {
                JobId = $"job-{call.Arg<AutoTagSubmitRequest>().MediaId}",
                Status = "Pending",
            }));
        backendApi.GetAutoTagJobStatusAsync("job-1", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new AutoTagJobStatusResponse
            {
                JobId = "job-1",
                Status = "Completed",
                IsCompleted = true,
                ParsedTags = [CreateTagDto(1, "warrior"),],
                UnparseableTags = ["glowing sword", "still unknown",],
            }));
        backendApi.GetAutoTagJobStatusAsync("job-2", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new AutoTagJobStatusResponse
            {
                JobId = "job-2",
                Status = "Completed",
                IsCompleted = true,
                ParsedTags = [],
                UnparseableTags = ["glowing sword",],
            }));

        using var vm = CreateViewModel(database, backendApi, signalR);
        vm.PollInterval = TimeSpan.FromMilliseconds(10);

        await vm.InitializeForCollectionAsync(1, "Fantasy");
        vm.TagAllMissing();
        await WaitUntilAsync(() => !vm.IsTaggingActive && vm.Warnings.Count == 3);

        Assert.Contains("glowing sword", vm.VisibleItems[0].UnparseableSummary);
        Assert.Contains("still unknown", vm.VisibleItems[0].UnparseableSummary);
        Assert.Contains("glowing sword", vm.VisibleItems[1].UnparseableSummary);

        // User creates the "glowing sword" tag in Tag Manager -> server broadcasts TagsUpdated
        database.ParseTagAsync("glowing sword").Returns(CreateTagDto(55, "glowing sword"));
        database.ParseTagAsync("still unknown").Returns((AppliedTagDTO?)null);

        signalR.OnTagsUpdated += Raise.Event<Action>();

        await WaitUntilAsync(() => vm.Warnings.Count == 1);

        // "glowing sword" was automatically added as a pending tag to both images and its warnings cleared
        Assert.Equal(["warrior", "glowing sword",], vm.VisibleItems[0].PendingTags.Select(t => t.Text).ToList());
        Assert.Equal(["glowing sword",], vm.VisibleItems[1].PendingTags.Select(t => t.Text).ToList());
        Assert.DoesNotContain("glowing sword", vm.VisibleItems[0].UnparseableSummary);
        Assert.Contains("still unknown", vm.VisibleItems[0].UnparseableSummary);
        Assert.Equal(string.Empty, vm.VisibleItems[1].UnparseableSummary);
        Assert.Single(vm.Warnings);
        Assert.Equal("still unknown", vm.Warnings[0].RawTag);
    }

    [Fact]
    public async Task DismissUnparseableTags_ClearsAllUnparseableWarningsOnlyForThatImage()
    {
        var database = CreateConfiguredDatabase(
            [
                new MediaFileDTO("noisy.png", "h1") { Id = 1, MediaType = MediaType.Png, },
                new MediaFileDTO("other.png", "h2") { Id = 2, MediaType = MediaType.Png, },
            ],
            new Dictionary<long, List<AppliedTagDTO>>
            {
                [1] = [],
                [2] = [],
            });

        var noisyTags = Enumerable.Range(1, 80).Select(i => $"nonsense tag {i}").ToList();

        var backendApi = Substitute.For<IBackendAPI>();
        backendApi.SubmitAutoTagJobAsync(Arg.Any<AutoTagSubmitRequest>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult(new AutoTagJobSubmissionResponse
            {
                JobId = $"job-{call.Arg<AutoTagSubmitRequest>().MediaId}",
                Status = "Pending",
            }));
        backendApi.GetAutoTagJobStatusAsync("job-1", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new AutoTagJobStatusResponse
            {
                JobId = "job-1",
                Status = "Completed",
                IsCompleted = true,
                ParsedTags = [CreateTagDto(1, "cat"),],
                UnparseableTags = noisyTags,
            }));
        backendApi.GetAutoTagJobStatusAsync("job-2", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new AutoTagJobStatusResponse
            {
                JobId = "job-2",
                Status = "Completed",
                IsCompleted = true,
                ParsedTags = [],
                UnparseableTags = ["keep me",],
            }));

        using var vm = CreateViewModel(database, backendApi);
        vm.PollInterval = TimeSpan.FromMilliseconds(10);

        await vm.InitializeForCollectionAsync(1, "Noisy");
        vm.TagAllMissing();
        await WaitUntilAsync(() => !vm.IsTaggingActive && vm.Warnings.Count == 81);

        Assert.True(vm.VisibleItems[0].HasUnparseableSummary);
        Assert.True(vm.VisibleItems[1].HasUnparseableSummary);

        // Dismiss all 80 unparseable warnings on image 1 in one click
        vm.VisibleItems[0].DismissUnparseableTags();

        Assert.False(vm.VisibleItems[0].HasUnparseableSummary);
        Assert.Equal(string.Empty, vm.VisibleItems[0].UnparseableSummary);
        Assert.True(vm.VisibleItems[1].HasUnparseableSummary);
        Assert.Single(vm.Warnings);
        Assert.Equal(2, vm.Warnings[0].MediaId);
        Assert.Equal("keep me", vm.Warnings[0].RawTag);
    }

    [Fact]
    public async Task RequestSingleItemAutoTag_DuringLongQueue_RunsAtFrontOfQueue()
    {
        // Image 1 is already tagged (user will request re-tagging it); images 2..5 are untagged
        var database = CreateConfiguredDatabase(
            [
                new MediaFileDTO("img1.png", "h1") { Id = 1, MediaType = MediaType.Png, },
                new MediaFileDTO("img2.png", "h2") { Id = 2, MediaType = MediaType.Png, },
                new MediaFileDTO("img3.png", "h3") { Id = 3, MediaType = MediaType.Png, },
                new MediaFileDTO("img4.png", "h4") { Id = 4, MediaType = MediaType.Png, },
                new MediaFileDTO("img5.png", "h5") { Id = 5, MediaType = MediaType.Png, },
            ],
            new Dictionary<long, List<AppliedTagDTO>>
            {
                [1] = [CreateTagDto(10, "old tag"),],
                [2] = [],
                [3] = [],
                [4] = [],
                [5] = [],
            });

        var releaseInitialJobs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var submissionOrder = new List<long>();
        var orderLock = new Lock();

        var backendApi = Substitute.For<IBackendAPI>();
        backendApi.SubmitAutoTagJobAsync(Arg.Any<AutoTagSubmitRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var req = call.Arg<AutoTagSubmitRequest>();
                lock (orderLock)
                    submissionOrder.Add(req.MediaId);

                return Task.FromResult(new AutoTagJobSubmissionResponse
                {
                    JobId = $"job-{req.MediaId}",
                    Status = "Pending",
                });
            });
        backendApi.GetAutoTagJobStatusAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                var jobId = call.Arg<string>();
                if (jobId is "job-2" or "job-3")
                    await releaseInitialJobs.Task;

                return new AutoTagJobStatusResponse
                {
                    JobId = jobId,
                    Status = "Completed",
                    IsCompleted = true,
                    ParsedTags = [CreateTagDto(20, "tag"),],
                };
            });

        using var vm = CreateViewModel(database, backendApi);
        vm.PollInterval = TimeSpan.FromMilliseconds(10);

        await vm.InitializeForCollectionAsync(1, "Priority Test");

        // Queue untagged images 2, 3, 4, 5 -> 2 and 3 start running, 4 and 5 stay queued
        vm.TagAllMissing();
        await WaitUntilAsync(() =>
        {
            lock (orderLock)
                return submissionOrder.Count == 2;
        });

        // User requests re-tagging image 1 while 4 and 5 are waiting in the queue
        vm.VisibleItems[0].RequestAutoTag();

        // Let the first two active jobs finish
        releaseInitialJobs.TrySetResult();

        await WaitUntilAsync(() => !vm.IsTaggingActive && vm.VisibleItems[0].State == AutoTagItemState.Completed);

        List<long> observedOrder;
        lock (orderLock)
            observedOrder = submissionOrder.ToList();

        Assert.Equal(5, observedOrder.Count);
        // Image 1 must be submitted immediately after the first two active jobs (index 2), ahead of queued 4 & 5
        Assert.Equal(1L, observedOrder[2]);
    }

    [Fact]
    public async Task ApplyCurrentPagePendingTags_AppliesOnlyVisiblePageAndLeavesOtherPagesPending()
    {
        var media = Enumerable.Range(1, 30)
            .Select(i => new MediaFileDTO($"img_{i}.png", $"h{i}") { Id = i, MediaType = MediaType.Png, })
            .ToList();

        // Image 2 on page 1 and image 28 on page 2 are untagged
        var tagsByMedia = media.ToDictionary(
            m => m.Id,
            m => m.Id is 2 or 28
                ? new List<AppliedTagDTO>()
                : new List<AppliedTagDTO> { CreateTagDto(10, "existing"), });

        var database = CreateConfiguredDatabase(media, tagsByMedia);
        var backendApi = Substitute.For<IBackendAPI>();
        backendApi.SubmitAutoTagJobAsync(Arg.Any<AutoTagSubmitRequest>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult(new AutoTagJobSubmissionResponse
            {
                JobId = $"job-{call.Arg<AutoTagSubmitRequest>().MediaId}",
                Status = "Pending",
            }));
        backendApi.GetAutoTagJobStatusAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult(new AutoTagJobStatusResponse
            {
                JobId = call.Arg<string>(),
                Status = "Completed",
                IsCompleted = true,
                ParsedTags = [CreateTagDto(50, "new tag"),],
            }));

        using var vm = CreateViewModel(database, backendApi);
        vm.PollInterval = TimeSpan.FromMilliseconds(10);

        await vm.InitializeForCollectionAsync(1, "Piece-Meal Apply");
        vm.TagAllMissing();
        await WaitUntilAsync(() => !vm.IsTaggingActive && vm.TotalPendingTagCount == 2);

        Assert.Equal(1, vm.CurrentPage);
        Assert.Equal(1, vm.CurrentPagePendingTagCount);
        Assert.True(vm.CanApplyCurrentPage);

        await vm.ApplyCurrentPagePendingTagsAsync();

        // Only page 1's image (ID 2) was saved; page 2's image (ID 28) remains pending
        await database.Received(1).AddParsedAppliedTagsToMediaAsync(
            Arg.Is<List<long>>(ids => ids.SequenceEqual(new[] { 2L, })),
            Arg.Any<List<AppliedTagDTO>>());
        await database.DidNotReceive().AddParsedAppliedTagsToMediaAsync(
            Arg.Is<List<long>>(ids => ids.SequenceEqual(new[] { 28L, })),
            Arg.Any<List<AppliedTagDTO>>());

        Assert.Equal(0, vm.CurrentPagePendingTagCount);
        Assert.False(vm.CanApplyCurrentPage);
        Assert.Equal(1, vm.TotalPendingTagCount);
        Assert.True(vm.CanApply);

        // Switching to page 2 shows its pending tag and enables Apply Page again
        vm.GoToNextPage();
        Assert.Equal(1, vm.CurrentPagePendingTagCount);
        Assert.True(vm.CanApplyCurrentPage);
    }

    [Fact]
    public void BuildCombinedPrompt_FormatsCollectionNameAndFirstTwentyTagsOrNoKnownTags()
    {
        var noTagsPrompt = AutoTaggingWindowViewModel.BuildCombinedPrompt(
            "Base prompt.",
            AutoTaggingWindowViewModel.DefaultWindowPromptTemplate,
            "Beach Photos",
            []);

        Assert.Equal(
            "Base prompt.\nThis image is part of collection 'Beach Photos' where the name may give clues as to the content. Already known tags on the image are: no tags are yet known for this image",
            noTagsPrompt);

        var twentyFiveTags = Enumerable.Range(1, 25).Select(i => $"tag{i}").ToList();
        var cappedPrompt = AutoTaggingWindowViewModel.BuildCombinedPrompt(
            "Base prompt.",
            "Collection={0}; Tags={1}; Literal={keep}",
            "Series {1}",
            twentyFiveTags);

        var expectedFirst20 = string.Join(", ", Enumerable.Range(1, 20).Select(i => $"tag{i}"));
        Assert.Equal(
            $"Base prompt.\nCollection=Series {{1}}; Tags={expectedFirst20}; Literal={{keep}}",
            cappedPrompt);
    }

    [Fact]
    public async Task CustomWindowPrompt_IsRememberedAndCombinedWithSettingsDefaultOnRequests()
    {
        var database = CreateConfiguredDatabase(
            [new MediaFileDTO("hero.png", "h1") { Id = 1, MediaType = MediaType.Png, },],
            new Dictionary<long, List<AppliedTagDTO>>
            {
                [1] = [],
            });
        database.GetCollectionAsync(1).Returns(new CollectionDTO("Sci-Fi Concept Art") { Id = 1, });

        AutoTagSubmitRequest? capturedRequest = null;
        var backendApi = Substitute.For<IBackendAPI>();
        backendApi.SubmitAutoTagJobAsync(Arg.Any<AutoTagSubmitRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                capturedRequest = call.Arg<AutoTagSubmitRequest>();
                return Task.FromResult(new AutoTagJobSubmissionResponse { JobId = "job-1", Status = "Pending", });
            });
        backendApi.GetAutoTagJobStatusAsync("job-1", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new AutoTagJobStatusResponse
            {
                JobId = "job-1",
                Status = "Completed",
                IsCompleted = true,
                ParsedTags = [CreateTagDto(1, "spaceship"),],
            }));

        using var vm = CreateViewModel(database, backendApi);
        vm.PollInterval = TimeSpan.FromMilliseconds(10);

        await vm.InitializeForCollectionAsync(1, "Sci-Fi Concept Art");

        vm.WindowPromptTemplate = "Focus on sci-fi elements from '{0}'. Known: {1}";
        vm.TagNextUntagged();
        await WaitUntilAsync(() => !vm.IsTaggingActive && vm.VisibleItems[0].State == AutoTagItemState.Completed);

        Assert.NotNull(capturedRequest);
        Assert.Equal(
            "Return tags only.\nFocus on sci-fi elements from 'Sci-Fi Concept Art'. Known: no tags are yet known for this image",
            capturedRequest.CustomPrompt);

        vm.ResetWindowPromptToDefault();
        Assert.Equal(AutoTaggingWindowViewModel.DefaultWindowPromptTemplate, vm.WindowPromptTemplate);
    }

    [Fact]
    public async Task LargeCollection_DismissAllAndBatchReevaluation_UseBatchOperationsAndCoalesceEvents()
    {
        const int imageCount = 300;
        const int pendingTagsPerImage = 30;
        const int warningsPerImage = 44;

        var media = Enumerable.Range(1, imageCount)
            .Select(i => new MediaFileDTO($"img_{i}.png", $"h{i}") { Id = i, MediaType = MediaType.Png, })
            .ToList();
        var tagsByMedia = media.ToDictionary(m => m.Id, _ => new List<AppliedTagDTO>());

        var parsedTagsTemplate = Enumerable.Range(1, pendingTagsPerImage)
            .Select(i => CreateTagDto(i, $"tag_{i}"))
            .ToList();

        var database = CreateConfiguredDatabase(media, tagsByMedia);
        var signalR = Substitute.For<ISignalRService>();

        var backendApi = Substitute.For<IBackendAPI>();
        backendApi.SubmitAutoTagJobAsync(Arg.Any<AutoTagSubmitRequest>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult(new AutoTagJobSubmissionResponse
            {
                JobId = $"job-{call.Arg<AutoTagSubmitRequest>().MediaId}",
                Status = "Pending",
            }));
        backendApi.GetAutoTagJobStatusAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var jobId = call.Arg<string>();
                var mediaNumber = int.Parse(jobId["job-".Length..]);
                var unparseable = new List<string>(warningsPerImage) { "newly created tag", };
                for (var i = 1; i < warningsPerImage; ++i)
                    unparseable.Add($"unknown_{(mediaNumber % 50)}_{i}");

                return Task.FromResult(new AutoTagJobStatusResponse
                {
                    JobId = jobId,
                    Status = "Completed",
                    IsCompleted = true,
                    ParsedTags = parsedTagsTemplate,
                    UnparseableTags = unparseable,
                });
            });

        using var vm = CreateViewModel(database, backendApi, signalR);
        vm.PollInterval = TimeSpan.Zero;
        vm.ReevaluationDebounceDelay = TimeSpan.FromMilliseconds(30);

        await vm.InitializeForCollectionAsync(1, "Large Collection");
        vm.TagAllMissing();

        await WaitUntilAsync(() => !vm.IsTaggingActive && vm.TotalPendingTagCount == imageCount * pendingTagsPerImage,
            timeoutMs: 10000);

        Assert.Equal(imageCount * pendingTagsPerImage, vm.TotalPendingTagCount);
        Assert.Equal(imageCount * warningsPerImage, vm.Warnings.Count);

        // Dismiss All on an image must emit a single batch collection notification instead of one per warning
        var warningCollectionEvents = 0;
        vm.Warnings.CollectionChanged += (_, _) => ++warningCollectionEvents;

        vm.VisibleItems[0].DismissUnparseableTags();

        Assert.Equal(1, warningCollectionEvents);
        Assert.False(vm.VisibleItems[0].HasUnparseableSummary);
        Assert.Equal((imageCount - 1) * warningsPerImage, vm.Warnings.Count);

        // Simulate adding a new tag in Tag Manager: server sends both OnTagUpdated and OnTagsUpdated
        var resolvedTag = CreateTagDto(9999, "newly created tag");
        database.ParseTagsBatchAsync(Arg.Any<List<string>>(), true)
            .Returns(call =>
            {
                var requested = call.Arg<List<string>>();
                var found = new Dictionary<string, AppliedTagDTO>(StringComparer.OrdinalIgnoreCase);
                if (requested.Contains("newly created tag", StringComparer.OrdinalIgnoreCase))
                    found["newly created tag"] = resolvedTag;
                return Task.FromResult(found);
            });

        warningCollectionEvents = 0;
        signalR.OnTagUpdated += Raise.Event<Action<long>>(9999L);
        signalR.OnTagsUpdated += Raise.Event<Action>();

        await WaitUntilAsync(() => vm.TotalPendingTagCount == imageCount * pendingTagsPerImage + (imageCount - 1));

        // Coalesced into a single batch request and a single warning list reset notification
        Assert.Equal(1, warningCollectionEvents);
        Assert.Equal((imageCount - 1) * (warningsPerImage - 1), vm.Warnings.Count);
        await database.Received(1).ParseTagsBatchAsync(Arg.Any<List<string>>(), true);
        await database.DidNotReceive().ParseTagAsync(Arg.Any<string>());
    }

    [Fact]
    public void PendingTag_RemovingUpdatesCounts()
    {
        var changedCount = 0;
        var item = new AutoTaggingItemViewModel(
            new MediaFileDTO("sample.png", "h1") { Id = 1, MediaType = MediaType.Png, },
            [],
            null,
            null,
            null,
            () => ++changedCount);

        item.AppendPendingTags([CreateTagDto(1, "ai tag"),], isManual: false);
        item.AppendPendingTags([CreateTagDto(2, "manual tag"),], isManual: true);

        changedCount = 0;
        item.PendingTags[0].Remove();

        Assert.Single(item.PendingTags);
        Assert.Equal("manual tag", item.PendingTags[0].Text);
        Assert.Equal(1, changedCount);
    }

    [Fact]
    public async Task DismissWarningInAll_RemovesExactRawTagAcrossAllImagesInSingleBatch()
    {
        var database = CreateConfiguredDatabase(
            [
                new MediaFileDTO("img1.png", "h1") { Id = 1, MediaType = MediaType.Png, },
                new MediaFileDTO("img2.png", "h2") { Id = 2, MediaType = MediaType.Png, },
                new MediaFileDTO("img3.png", "h3") { Id = 3, MediaType = MediaType.Png, },
            ],
            new Dictionary<long, List<AppliedTagDTO>>
            {
                [1] = [],
                [2] = [],
                [3] = [],
            });

        var backendApi = Substitute.For<IBackendAPI>();
        backendApi.SubmitAutoTagJobAsync(Arg.Any<AutoTagSubmitRequest>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult(new AutoTagJobSubmissionResponse
            {
                JobId = $"job-{call.Arg<AutoTagSubmitRequest>().MediaId}",
                Status = "Pending",
            }));
        backendApi.GetAutoTagJobStatusAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var jobId = call.Arg<string>();
                List<string> unparseable = jobId switch
                {
                    "job-1" => ["cinematic lighting", "unique_one",],
                    "job-2" => ["cinematic lighting",],
                    _ => ["cinematic lighting", "unique_three",],
                };

                return Task.FromResult(new AutoTagJobStatusResponse
                {
                    JobId = jobId,
                    Status = "Completed",
                    IsCompleted = true,
                    ParsedTags = [CreateTagDto(1, "cat"),],
                    UnparseableTags = unparseable,
                });
            });

        using var vm = CreateViewModel(database, backendApi);
        vm.PollInterval = TimeSpan.Zero;

        await vm.InitializeForCollectionAsync(1, "Common Noise");
        vm.TagAllMissing();
        await WaitUntilAsync(() => !vm.IsTaggingActive && vm.Warnings.Count == 5);

        var warningCollectionEvents = 0;
        vm.Warnings.CollectionChanged += (_, _) => ++warningCollectionEvents;

        var commonWarning = vm.Warnings.First(w => w.RawTag == "cinematic lighting");
        commonWarning.DismissInAll();

        Assert.Equal(1, warningCollectionEvents);
        Assert.Equal(2, vm.Warnings.Count);
        Assert.DoesNotContain(vm.Warnings, w => w.RawTag == "cinematic lighting");
        Assert.Contains("unique_one", vm.VisibleItems[0].UnparseableSummary);
        Assert.DoesNotContain("cinematic lighting", vm.VisibleItems[0].UnparseableSummary);
        Assert.False(vm.VisibleItems[1].HasUnparseableSummary);
        Assert.Contains("unique_three", vm.VisibleItems[2].UnparseableSummary);
        Assert.DoesNotContain("cinematic lighting", vm.VisibleItems[2].UnparseableSummary);
    }

    [Fact]
    public async Task ApplyPendingTags_ClearsAllWarningsForAppliedImagesAndKeepsUnappliedImageWarnings()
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

        var signalR = Substitute.For<ISignalRService>();
        var img1Attempts = 0;

        var backendApi = Substitute.For<IBackendAPI>();
        backendApi.SubmitAutoTagJobAsync(Arg.Any<AutoTagSubmitRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var req = call.Arg<AutoTagSubmitRequest>();
                if (req.MediaId == 1)
                {
                    var attempt = Interlocked.Increment(ref img1Attempts);
                    return Task.FromResult(new AutoTagJobSubmissionResponse
                    {
                        JobId = $"job-1-{attempt}",
                        Status = "Pending",
                    });
                }

                return Task.FromResult(new AutoTagJobSubmissionResponse
                {
                    JobId = $"job-{req.MediaId}",
                    Status = "Pending",
                });
            });
        backendApi.GetAutoTagJobStatusAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var jobId = call.Arg<string>();
                return jobId switch
                {
                    "job-1-1" => Task.FromResult(new AutoTagJobStatusResponse
                    {
                        JobId = jobId,
                        Status = "Failed",
                        IsFailed = true,
                        ErrorMessage = "Temporary error",
                    }),
                    "job-1-2" => Task.FromResult(new AutoTagJobStatusResponse
                    {
                        JobId = jobId,
                        Status = "Completed",
                        IsCompleted = true,
                        ParsedTags = [CreateTagDto(1, "cat"),],
                        UnparseableTags = ["shared unknown", "img1 only unknown",],
                    }),
                    _ => Task.FromResult(new AutoTagJobStatusResponse
                    {
                        JobId = jobId,
                        Status = "Completed",
                        IsCompleted = true,
                        ParsedTags = [],
                        UnparseableTags = ["shared unknown",],
                    }),
                };
            });

        using var vm = CreateViewModel(database, backendApi, signalR);
        vm.PollInterval = TimeSpan.Zero;
        vm.ReevaluationDebounceDelay = TimeSpan.Zero;

        await vm.InitializeForCollectionAsync(1, "Warnings Clear Test");

        // First run: image 1 fails (creating a non-raw-tag error warning), image 2 returns only an unparseable tag
        vm.TagAllMissing();
        await WaitUntilAsync(() => !vm.IsTaggingActive && vm.Warnings.Count == 2);

        // Retry image 1: now succeeds with 1 parsed tag and 2 unparseable tags (error warning from attempt 1 still in list)
        vm.VisibleItems[0].RequestAutoTag();
        await WaitUntilAsync(() => !vm.IsTaggingActive && vm.VisibleItems[0].PendingTags.Count == 1);

        Assert.Equal(4, vm.Warnings.Count);
        Assert.Equal(3, vm.Warnings.Count(w => w.MediaId == 1));
        Assert.Equal(1, vm.Warnings.Count(w => w.MediaId == 2));

        var propertyNotifications = new List<string?>();
        vm.PropertyChanged += (_, args) => propertyNotifications.Add(args.PropertyName);

        // Apply pending tags (only image 1 has pending tags)
        await vm.ApplyPendingTagsAsync();

        // All warnings for image 1 (both unparseable and the earlier error warning) are cleared
        Assert.Single(vm.Warnings);
        Assert.Equal(2, vm.Warnings[0].MediaId);
        Assert.Equal("shared unknown", vm.Warnings[0].RawTag);
        Assert.False(vm.VisibleItems[0].HasUnparseableSummary);
        Assert.Equal(string.Empty, vm.VisibleItems[0].UnparseableSummary);
        Assert.False(vm.VisibleItems[0].HasError);
        Assert.True(vm.VisibleItems[1].HasUnparseableSummary);
        Assert.True(vm.HasWarnings);
        Assert.Equal("Warnings (1)", vm.WarningsButtonText);
        Assert.Contains(nameof(AutoTaggingWindowViewModel.WarningsButtonText), propertyNotifications);

        // Creating "shared unknown" later must only resolve for unapplied image 2, never resurrecting tags on image 1
        var resolvedSharedTag = CreateTagDto(50, "shared unknown");
        database.ParseTagsBatchAsync(Arg.Any<List<string>>(), true)
            .Returns(Task.FromResult(new Dictionary<string, AppliedTagDTO>(StringComparer.OrdinalIgnoreCase)
            {
                ["shared unknown"] = resolvedSharedTag,
            }));

        signalR.OnTagsUpdated += Raise.Event<Action>();
        await WaitUntilAsync(() => vm.Warnings.Count == 0);

        Assert.Empty(vm.VisibleItems[0].PendingTags);
        Assert.Equal(["shared unknown",], vm.VisibleItems[1].PendingTags.Select(t => t.Text).ToList());
        Assert.False(vm.HasWarnings);
    }

    [Fact]
    public async Task ApplyCurrentPagePendingTags_ClearsWarningsOnlyForAppliedCurrentPageImages()
    {
        var media = Enumerable.Range(1, 45)
            .Select(i => new MediaFileDTO($"img_{i}.png", $"h{i}") { Id = i, MediaType = MediaType.Png, })
            .ToList();

        // Images 2 (page 1), 15 (page 2), 32 and 38 (page 4) are untagged with page size 10
        var targetIds = new HashSet<long> { 2, 15, 32, 38, };
        var tagsByMedia = media.ToDictionary(
            m => m.Id,
            m => targetIds.Contains(m.Id)
                ? new List<AppliedTagDTO>()
                : new List<AppliedTagDTO> { CreateTagDto(10, "existing"), });

        var database = CreateConfiguredDatabase(media, tagsByMedia);
        var backendApi = Substitute.For<IBackendAPI>();
        backendApi.SubmitAutoTagJobAsync(Arg.Any<AutoTagSubmitRequest>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult(new AutoTagJobSubmissionResponse
            {
                JobId = $"job-{call.Arg<AutoTagSubmitRequest>().MediaId}",
                Status = "Pending",
            }));
        backendApi.GetAutoTagJobStatusAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var jobId = call.Arg<string>();
                return Task.FromResult(new AutoTagJobStatusResponse
                {
                    JobId = jobId,
                    Status = "Completed",
                    IsCompleted = true,
                    ParsedTags = [CreateTagDto(50, "new tag"),],
                    UnparseableTags = [$"unknown_for_{jobId}",],
                });
            });

        using var vm = CreateViewModel(database, backendApi);
        vm.PollInterval = TimeSpan.Zero;

        await vm.InitializeForCollectionAsync(1, "Paged Warnings");
        vm.PageSize = 10;
        vm.TagAllMissing();
        await WaitUntilAsync(() => !vm.IsTaggingActive && vm.Warnings.Count == 4);

        // Jump to page 4 (items 31..40) and apply it out of order while earlier pages remain unapplied
        vm.CurrentPage = 4;
        await vm.ApplyCurrentPagePendingTagsAsync();

        // Only page 4's images (32, 38) had their warnings cleared; earlier pages' images (2, 15) still have theirs
        Assert.Equal([2L, 15L,], vm.Warnings.Select(w => w.MediaId).OrderBy(id => id).ToList());
        Assert.False(vm.VisibleItems.Single(i => i.MediaId == 32).HasUnparseableSummary);
        Assert.False(vm.VisibleItems.Single(i => i.MediaId == 38).HasUnparseableSummary);
        Assert.True(vm.HasWarnings);
        Assert.Equal("Warnings (2)", vm.WarningsButtonText);

        // Go back to page 1 and verify image 2 still has its warning until page 1 is applied
        vm.GoToFirstPage();
        Assert.True(vm.VisibleItems.Single(i => i.MediaId == 2).HasUnparseableSummary);

        await vm.ApplyCurrentPagePendingTagsAsync();

        Assert.Single(vm.Warnings);
        Assert.Equal(15, vm.Warnings[0].MediaId);
        Assert.False(vm.VisibleItems.Single(i => i.MediaId == 2).HasUnparseableSummary);

        // Apply remaining pending tags (image 15 on page 2)
        await vm.ApplyPendingTagsAsync();

        Assert.Empty(vm.Warnings);
        Assert.False(vm.HasWarnings);
        Assert.Equal("Warnings (0)", vm.WarningsButtonText);
    }

    [Fact]
    public async Task ApplyPendingTags_PartialFailure_ClearsWarningsOnlyForSucceededImages()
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

        database.AddParsedAppliedTagsToMediaAsync(
                Arg.Is<List<long>>(ids => ids.Contains(2)),
                Arg.Any<List<AppliedTagDTO>>())
            .Returns(_ => Task.FromException(new InvalidOperationException("Simulated save failure")));

        var backendApi = Substitute.For<IBackendAPI>();
        backendApi.SubmitAutoTagJobAsync(Arg.Any<AutoTagSubmitRequest>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult(new AutoTagJobSubmissionResponse
            {
                JobId = $"job-{call.Arg<AutoTagSubmitRequest>().MediaId}",
                Status = "Pending",
            }));
        backendApi.GetAutoTagJobStatusAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var jobId = call.Arg<string>();
                return Task.FromResult(new AutoTagJobStatusResponse
                {
                    JobId = jobId,
                    Status = "Completed",
                    IsCompleted = true,
                    ParsedTags = [CreateTagDto(1, "tag"),],
                    UnparseableTags = [$"unparseable_{jobId}",],
                });
            });

        using var vm = CreateViewModel(database, backendApi);
        vm.PollInterval = TimeSpan.Zero;

        await vm.InitializeForCollectionAsync(1, "Partial Failure");
        vm.TagAllMissing();
        await WaitUntilAsync(() => !vm.IsTaggingActive && vm.Warnings.Count == 2);

        await vm.ApplyPendingTagsAsync();

        // Image 1 succeeded -> its warning was cleared; image 2 failed -> its warning remains
        Assert.Single(vm.Warnings);
        Assert.Equal(2, vm.Warnings[0].MediaId);
        Assert.False(vm.VisibleItems[0].HasUnparseableSummary);
        Assert.True(vm.VisibleItems[1].HasUnparseableSummary);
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

    private static AutoTaggingWindowViewModel CreateViewModel(IClientDatabaseService database, IBackendAPI backendApi,
        ISignalRService? signalR = null)
    {
        return new AutoTaggingWindowViewModel(
            Substitute.For<ILogger<AutoTaggingWindowViewModel>>(),
            database,
            backendApi,
            Substitute.For<IWindowService>(),
            signalR ?? Substitute.For<ISignalRService>(),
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
