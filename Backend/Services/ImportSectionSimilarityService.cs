using System.Collections.Concurrent;
using Backend.Operations;
using DualView.Shared.Models.DTO;
using DualView.Shared.Models.Enums;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Backend.Services;

public sealed class ImportSectionSimilarityService : IImportSectionSimilarityService
{
    private readonly ILogger<ImportSectionSimilarityService> logger;
    private readonly IServiceScopeFactory scopeFactory;
    private readonly IOperationsStorage operationsStorage;
    private readonly ConcurrentDictionary<long, VisualSimilarityGroupsDTO> lastGroups = new();

    public ImportSectionSimilarityService(ILogger<ImportSectionSimilarityService> logger,
        IServiceScopeFactory scopeFactory, IOperationsStorage operationsStorage)
    {
        this.logger = logger;
        this.scopeFactory = scopeFactory;
        this.operationsStorage = operationsStorage;
    }

    public Task<long> StartSortByVisualSimilarity(long sectionId, VisualSimilaritySortMode mode)
    {
        var operationId = operationsStorage.GetNextOperationId();
        var operation = new ImportSectionVisualSimilaritySortOperation(operationId, sectionId, mode, logger,
            scopeFactory, OnGroupsCreated);
        operationsStorage.RegisterOperation(operation);
        _ = Task.Run(operation.Run);
        return Task.FromResult(operationId);
    }

    public VisualSimilarityGroupsDTO? GetLastSimilarityGroups(long sectionId)
    {
        return lastGroups.GetValueOrDefault(sectionId);
    }

    private void OnGroupsCreated(long sectionId, VisualSimilarityGroupsDTO groups)
    {
        lastGroups[sectionId] = groups;
    }
}
