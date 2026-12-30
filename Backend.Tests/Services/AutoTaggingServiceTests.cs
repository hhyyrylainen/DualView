using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Backend.Models;
using Backend.Services;
using Backend.Tests.Database.Tests;
using DualView.Shared.Models;
using DualView.Shared.Models.Enums;
using DualView.Shared.Requests;
using DualView.Shared.Utils;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace Backend.Tests.Services;

public class AutoTaggingServiceTests
{
    [Fact]
    public async Task SubmitImageTaggingAsync_FailsWhenNotConfigured()
    {
        var database = Substitute.For<IDatabaseService>();
        database.GetAppSettingsAsync().Returns(new DualViewSettings
        {
            AIRunManagerUrl = null,
            AIRunManagerAccessKey = null,
        });

        var service = CreateService(database, new StubHttpMessageHandler(_ =>
            throw new InvalidOperationException("Should not call HTTP when unconfigured")));

        var result = await service.SubmitImageTaggingAsync(new AutoTagSubmitRequest { MediaId = 1, },
            TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal(400, result.StatusCode);
        Assert.Contains("URL", result.ErrorMessage);
    }

    [Fact]
    public async Task SubmitImageTaggingAsync_SendsMultipartRequestWithApiKeyAndExistingTags()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"dualview_autotag_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var media = new MediaFile("sample.png", "abcdef1234567890")
            {
                Id = 42,
                MediaType = MediaType.Png,
            };
            var mediaPath = Path.Combine(tempDir, media.PathRelativeToStorage());
            Directory.CreateDirectory(Path.GetDirectoryName(mediaPath)!);
            await File.WriteAllBytesAsync(mediaPath, [0x89, 0x50, 0x4E, 0x47,], TestContext.Current.CancellationToken);

            var database = Substitute.For<IDatabaseService>();
            database.GetAppSettingsAsync().Returns(new DualViewSettings
            {
                LocalMediaStorageLocation = tempDir,
                AIRunManagerUrl = "http://localhost:5123",
                AIRunManagerAccessKey = "secret-api-key",
                AIRunManagerImageTaggingPrompt = "Return tags only.",
            });
            database.GetMediaByIdAsync(42).Returns(media);

            string? capturedApiKey = null;
            Uri? capturedUri = null;
            string? capturedBody = null;

            var handler = new StubHttpMessageHandler(async request =>
            {
                capturedUri = request.RequestUri;
                if (request.Headers.TryGetValues(AutoTaggingService.ApiKeyHeaderName, out var values))
                    capturedApiKey = values.FirstOrDefault();
                capturedBody = request.Content != null
                    ? await request.Content.ReadAsStringAsync()
                    : null;

                return new HttpResponseMessage(HttpStatusCode.Accepted)
                {
                    Content = JsonContent.Create(new
                    {
                        jobId = "job-123",
                        status = "Pending",
                        createdAt = DateTime.UtcNow,
                    }),
                };
            });

            var service = CreateService(database, handler);
            var result = await service.SubmitImageTaggingAsync(new AutoTagSubmitRequest
            {
                MediaId = 42,
                ExistingTags = ["existing tag", "another tag",],
            }, TestContext.Current.CancellationToken);

            Assert.True(result.Success);
            Assert.Equal(202, result.StatusCode);
            Assert.NotNull(result.Value);
            Assert.Equal("job-123", result.Value.JobId);
            Assert.Equal("http://localhost:5123/api/v1/ExternalApi/imageIdentification", capturedUri?.ToString());
            Assert.Equal("secret-api-key", capturedApiKey);
            Assert.NotNull(capturedBody);
            Assert.Contains("Return tags only.", capturedBody);
            Assert.Contains("existing tag, another tag", capturedBody);
            Assert.Contains("sample.png", capturedBody);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task SubmitImageTaggingAsync_RejectsVideoMedia()
    {
        var database = Substitute.For<IDatabaseService>();
        database.GetAppSettingsAsync().Returns(new DualViewSettings
        {
            AIRunManagerUrl = "http://localhost:5123",
            AIRunManagerAccessKey = "secret-api-key",
        });
        database.GetMediaByIdAsync(7).Returns(new MediaFile("clip.mp4", "hash")
        {
            Id = 7,
            MediaType = MediaType.Mp4,
        });

        var service = CreateService(database, new StubHttpMessageHandler(_ =>
            throw new InvalidOperationException("Should not call HTTP for videos")));

        var result = await service.SubmitImageTaggingAsync(new AutoTagSubmitRequest { MediaId = 7, },
            TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal(400, result.StatusCode);
        Assert.Contains("Only image", result.ErrorMessage);
    }

    [Fact]
    public async Task GetJobStatusAsync_ParsesValidTagsAndReportsUnparseableWarnings()
    {
        var database = Substitute.For<IDatabaseService>();
        database.GetAppSettingsAsync().Returns(new DualViewSettings
        {
            AIRunManagerUrl = "http://localhost:5123/",
            AIRunManagerAccessKey = "secret-api-key",
        });

        var catTag = new Tag("cat", TagCategory.DescribeCharacterObject) { Id = 1, };
        var skyTag = new Tag("blue sky", TagCategory.DescribeCharacterObject) { Id = 2, };
        database.GetTagAsync(1).Returns(catTag);
        database.GetTagAsync(2).Returns(skyTag);

        var tagParser = Substitute.For<ITagParser>();
        tagParser.ParseTagsBatchAsync(Arg.Any<IReadOnlyCollection<string>>(), true)
            .Returns(new Dictionary<string, AppliedTag>(StringComparer.OrdinalIgnoreCase)
            {
                ["cat"] = new AppliedTag(1) { Tag = catTag, },
                ["cats"] = new AppliedTag(1) { Tag = catTag, },
                ["blue_sky"] = new AppliedTag(2) { Tag = skyTag, },
            });

        var handler = new StubHttpMessageHandler(request =>
        {
            Assert.Equal("http://localhost:5123/api/v1/ExternalApi/jobs/job-999", request.RequestUri?.ToString());
            Assert.Equal("secret-api-key",
                request.Headers.GetValues(AutoTaggingService.ApiKeyHeaderName).Single());

            var payload = JsonSerializer.Serialize(new
            {
                jobId = "job-999",
                status = "Completed",
                isCompleted = true,
                isFailed = false,
                result = "cat, cats, blue_sky, made up hallucination",
                processingTimeSeconds = 1.5f,
                createdAt = DateTime.UtcNow,
                updatedAt = DateTime.UtcNow,
            });

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json"),
            });
        });

        var service = CreateService(database, handler, tagParser);
        var result = await service.GetJobStatusAsync("job-999", TestContext.Current.CancellationToken);

        Assert.True(result.Success);
        Assert.NotNull(result.Value);
        Assert.True(result.Value.IsCompleted);
        Assert.False(result.Value.IsFailed);

        var parsedNames = result.Value.ParsedTags.Select(AppliedTagText.ToText).ToList();
        Assert.Equal(["cat", "blue sky",], parsedNames);
        Assert.Equal(["made up hallucination",], result.Value.UnparseableTags);
    }

    [Fact]
    public void DualViewSettings_UpdateFromClient_PersistsAIRunManagerConfiguration()
    {
        var existing = new DualViewSettings();
        var updated = new DualViewSettings
        {
            AIRunManagerUrl = "http://127.0.0.1:5000",
            AIRunManagerAccessKey = "arm_test_key",
            AIRunManagerImageTaggingPrompt = "Custom prompt",
        };

        existing.UpdateFromClient(updated);

        Assert.Equal("http://127.0.0.1:5000", existing.AIRunManagerUrl);
        Assert.Equal("arm_test_key", existing.AIRunManagerAccessKey);
        Assert.Equal("Custom prompt", existing.AIRunManagerImageTaggingPrompt);
    }

    [Fact]
    public async Task DatabaseService_GetCollectionMediaAppliedTagsAsync_ReturnsTagsPerCollectionMedia()
    {
        await using var context = SqliteTestHelpers.CreateContext(seed: true);
        var db = SqliteTestHelpers.CreateService(context);

        var collection = new Collection("AutoTag Test Collection");
        var media1 = new MediaFile("one.png", "hash1") { MediaType = MediaType.Png, };
        var media2 = new MediaFile("two.png", "hash2") { MediaType = MediaType.Png, };
        context.Collections.Add(collection);
        context.MediaFiles.AddRange(media1, media2);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        await db.AddMediaToCollection([media1.Id, media2.Id,], collection.Id, 0);
        var tagId = await db.CreateTagAsync("forest", TagCategory.DescribeCharacterObject);
        await db.AddAppliedTagToMediaAsync(media1.Id, tagId, null, null, null);

        var map = await db.GetCollectionMediaAppliedTagsAsync(collection.Id);

        Assert.Equal(2, map.Count);
        Assert.Single(map[media1.Id]);
        Assert.Equal("forest", AppliedTagText.ToText(map[media1.Id][0]));
        Assert.Empty(map[media2.Id]);
    }

    private static AutoTaggingService CreateService(IDatabaseService database, HttpMessageHandler handler,
        ITagParser? tagParser = null)
    {
        return new AutoTaggingService(
            Substitute.For<ILogger<AutoTaggingService>>(),
            database,
            Substitute.For<IDataFolderService>(),
            Substitute.For<IMediaProcessingService>(),
            tagParser ?? Substitute.For<ITagParser>(),
            new HttpClient(handler));
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> responder)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            return responder(request);
        }
    }
}
