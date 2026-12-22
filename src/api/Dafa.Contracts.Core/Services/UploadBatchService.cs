using System.Text.Json;
using Dafa.Contracts.Core.Abstractions;
using Dafa.Contracts.Core.Common;
using Dafa.Contracts.Core.Domain;
using Dafa.Contracts.Core.Dtos;
using Microsoft.EntityFrameworkCore;

namespace Dafa.Contracts.Core.Services;

/// <summary>
/// December 2026 (multi-document upload): several files uploaded together. Each file is read as on a
/// single upload (OCR for scans, suggested fields and role) and kept as a pending upload of the batch.
/// The browser sorts the files into proposed records and keeps its working state on the batch, so the
/// user can leave and come back. Records are created with the normal create call (one per group, with
/// the other files as attached uploads); a batch whose files are all used is removed. Private to its creator.
/// </summary>
public class UploadBatchService
{
    public const int MaxFiles = 20;
    public const int MaxOpenBatches = 5;
    public const int KeepDays = 14;
    public const int MaxStateBytes = 512 * 1024;

    private readonly IAppDbContext _db;
    private readonly IClock _clock;
    private readonly IntakeService _intake;
    private readonly AuditService _audit;

    public UploadBatchService(IAppDbContext db, IClock clock, IntakeService intake, AuditService audit)
    {
        _db = db;
        _clock = clock;
        _intake = intake;
        _audit = audit;
    }

    public async Task<List<UploadBatchSummaryDto>> ListMineAsync(CancellationToken cancellationToken = default)
    {
        var profile = await _intake.RequireCreatorAsync(cancellationToken);
        var userId = profile.UserId;
        var batches = await _db.UploadBatches.AsNoTracking()
            .Where(b => b.CreatedById == userId)
            .OrderByDescending(b => b.UpdatedAt)
            .ToListAsync(cancellationToken);
        var ids = batches.Select(b => b.Id).ToList();
        var counts = await _db.PendingUploads.AsNoTracking()
            .Where(u => u.BatchId != null && ids.Contains(u.BatchId.Value))
            .GroupBy(u => u.BatchId!.Value)
            .Select(g => new { Id = g.Key, Count = g.Count() })
            .ToListAsync(cancellationToken);
        return batches.Select(b => Summary(b, counts.FirstOrDefault(c => c.Id == b.Id)?.Count ?? 0)).ToList();
    }

    public async Task<UploadBatchDto> CreateAsync(CancellationToken cancellationToken = default)
    {
        var profile = await _intake.RequireCreatorAsync(cancellationToken);
        var userId = profile.UserId;
        var open = await _db.UploadBatches.CountAsync(b => b.CreatedById == userId, cancellationToken);
        if (open >= MaxOpenBatches)
        {
            throw new InputValidationException("batch",
                "You have " + MaxOpenBatches + " unfinished uploads. Finish or discard one first.");
        }
        var now = _clock.UtcNow;
        var batch = new UploadBatch { Id = Guid.NewGuid(), CreatedById = userId, CreatedAt = now, UpdatedAt = now, StateJson = "{}" };
        _db.UploadBatches.Add(batch);
        _audit.Record("intake.batch-started", "Started a multi-document upload");
        await _db.SaveChangesAsync(cancellationToken);
        return await GetAsync(batch.Id, cancellationToken);
    }

    public async Task<UploadBatchDto> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var batch = await FindMineAsync(id, cancellationToken);
        var files = await _db.PendingUploads.AsNoTracking()
            .Where(u => u.BatchId == id)
            .OrderBy(u => u.CreatedAt)
            // Without the content: up to 25 MB a file.
            .Select(u => new { u.Id, u.FileName, u.Size, u.AnalysisJson })
            .ToListAsync(cancellationToken);
        var dto = new UploadBatchDto
        {
            Id = batch.Id,
            CreatedAt = batch.CreatedAt,
            UpdatedAt = batch.UpdatedAt,
            ExpiresAt = batch.UpdatedAt.AddDays(KeepDays),
            FileCount = files.Count,
            MaxFiles = MaxFiles,
            State = ParseState(batch.StateJson)
        };
        foreach (var file in files)
        {
            var result = string.IsNullOrEmpty(file.AnalysisJson) ? null : JsonDefaults.Read<ExtractResultDto>(file.AnalysisJson);
            result ??= new ExtractResultDto { FileName = file.FileName, Size = file.Size };
            result.UploadId = file.Id;
            dto.Files.Add(result);
        }
        return dto;
    }

    public async Task<ExtractResultDto> AddFileAsync(Guid id, string fileName, byte[] content, CancellationToken cancellationToken = default)
    {
        var profile = await _intake.RequireCreatorAsync(cancellationToken);
        var batch = await FindMineAsync(id, cancellationToken);
        var count = await _db.PendingUploads.CountAsync(u => u.BatchId == id, cancellationToken);
        if (count >= MaxFiles)
        {
            throw new InputValidationException("file", "An upload can hold at most " + MaxFiles + " files. Start another upload for the rest.");
        }
        batch.UpdatedAt = _clock.UtcNow;
        return await _intake.AnalyzeAndStageAsync(profile, fileName, content, id, cancellationToken);
    }

    public async Task RemoveFileAsync(Guid id, Guid uploadId, CancellationToken cancellationToken = default)
    {
        var batch = await FindMineAsync(id, cancellationToken);
        var upload = await _db.PendingUploads.FirstOrDefaultAsync(u => u.Id == uploadId && u.BatchId == id, cancellationToken);
        if (upload is null)
        {
            throw new NotFoundException("File not found.");
        }
        _db.PendingUploads.Remove(upload);
        batch.UpdatedAt = _clock.UtcNow;
        await _db.SaveChangesAsync(cancellationToken);
    }

    public async Task<UploadBatchSummaryDto> SaveStateAsync(Guid id, UploadBatchStateInput input, CancellationToken cancellationToken = default)
    {
        var batch = await FindMineAsync(id, cancellationToken);
        if (input.State.ValueKind != JsonValueKind.Object)
        {
            throw new InputValidationException("state", "The upload state must be a JSON object.");
        }
        var json = input.State.GetRawText();
        if (json.Length > MaxStateBytes)
        {
            throw new InputValidationException("state", "The upload state is too large.");
        }
        batch.StateJson = json;
        batch.UpdatedAt = _clock.UtcNow;
        await _db.SaveChangesAsync(cancellationToken);
        var count = await _db.PendingUploads.CountAsync(u => u.BatchId == id, cancellationToken);
        return Summary(batch, count);
    }

    /// <summary>Discards the batch and every file in it that is not used by a record yet.</summary>
    public async Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var batch = await FindMineAsync(id, cancellationToken);
        var uploadIds = await _db.PendingUploads.AsNoTracking().Where(u => u.BatchId == id).Select(u => u.Id).ToListAsync(cancellationToken);
        foreach (var uploadId in uploadIds)
        {
            _db.PendingUploads.Remove(new PendingUpload { Id = uploadId });
        }
        _db.UploadBatches.Remove(batch);
        _audit.Record("intake.batch-closed", uploadIds.Count == 0
            ? "Finished a multi-document upload"
            : "Discarded a multi-document upload with " + uploadIds.Count + " unused files");
        await _db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// The job's clean-up: batches untouched for <see cref="KeepDays"/> days go, with their files.
    /// Returns how many batches were removed.
    /// </summary>
    public static async Task<int> PurgeAsync(IAppDbContext db, DateTime utcNow, CancellationToken cancellationToken = default)
    {
        var cutoff = utcNow.AddDays(-KeepDays);
        var old = await db.UploadBatches.AsNoTracking().Where(b => b.UpdatedAt < cutoff).Select(b => b.Id).ToListAsync(cancellationToken);
        if (old.Count == 0)
        {
            return 0;
        }
        foreach (var upload in db.PendingUploads.Local.Where(u => u.BatchId != null && old.Contains(u.BatchId.Value)).ToList())
        {
            db.PendingUploads.Remove(upload);
        }
        foreach (var batch in db.UploadBatches.Local.Where(b => old.Contains(b.Id)).ToList())
        {
            db.UploadBatches.Remove(batch);
        }
        await db.SaveChangesAsync(cancellationToken);
        // Set-based deletes: the upload rows hold the file content (up to 25 MB each).
        await db.PendingUploads.Where(u => u.BatchId != null && old.Contains(u.BatchId.Value)).ExecuteDeleteAsync(cancellationToken);
        await db.UploadBatches.Where(b => old.Contains(b.Id)).ExecuteDeleteAsync(cancellationToken);
        return old.Count;
    }

    private async Task<UploadBatch> FindMineAsync(Guid id, CancellationToken cancellationToken)
    {
        var profile = await _intake.RequireCreatorAsync(cancellationToken);
        var batch = await _db.UploadBatches.FirstOrDefaultAsync(b => b.Id == id, cancellationToken);
        // Someone else's batch is reported as missing: batches are private.
        if (batch is null || batch.CreatedById != profile.UserId)
        {
            throw new NotFoundException("Upload not found. It may have been finished, discarded or removed after " + KeepDays + " days.");
        }
        return batch;
    }

    private static UploadBatchSummaryDto Summary(UploadBatch batch, int count) => new()
    {
        Id = batch.Id,
        CreatedAt = batch.CreatedAt,
        UpdatedAt = batch.UpdatedAt,
        ExpiresAt = batch.UpdatedAt.AddDays(KeepDays),
        FileCount = count
    };

    private static JsonElement ParseState(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            using var empty = JsonDocument.Parse("{}");
            return empty.RootElement.Clone();
        }
    }
}
