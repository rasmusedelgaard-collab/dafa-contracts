using Dafa.Contracts.Core.Abstractions;
using Dafa.Contracts.Core.Common;
using Dafa.Contracts.Core.Domain;
using Dafa.Contracts.Core.Dtos;
using Microsoft.EntityFrameworkCore;

namespace Dafa.Contracts.Core.Services;

public class ObligationService
{
    private readonly IAppDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IContractAccessService _access;
    private readonly IClock _clock;
    private readonly AuditService _audit;

    public ObligationService(IAppDbContext db, ICurrentUser currentUser, IContractAccessService access, IClock clock, AuditService audit)
    {
        _db = db;
        _currentUser = currentUser;
        _access = access;
        _clock = clock;
        _audit = audit;
    }

    public async Task<List<ObligationDto>> ListAsync(Guid contractId, CancellationToken cancellationToken = default)
    {
        await _access.GetReadableAsync(contractId, false, cancellationToken);
        var reference = await ReferenceData.LoadAsync(_db, cancellationToken);
        var obligations = await _db.Obligations.AsNoTracking().Where(o => o.ContractId == contractId).ToListAsync(cancellationToken);
        return obligations
            .OrderBy(o => o.Status)
            .ThenBy(o => o.DueDate ?? DateOnly.MaxValue)
            .Select(o => ContractQueryService.ToObligationDto(o, reference))
            .ToList();
    }

    /// <summary>Owner, delegate, responsible and administrators manage obligations; so does the obligation's own responsible.</summary>
    private async Task<Contract> RequireManageAsync(Guid contractId, Obligation? obligation, CancellationToken cancellationToken)
    {
        var contract = await _access.GetReadableAsync(contractId, false, cancellationToken);
        var profile = await _currentUser.GetProfileAsync(cancellationToken);
        var allowed = profile.IsAdmin
            || ContractAccessRules.IsOnContract(profile, contract)
            || (obligation is not null && obligation.ResponsibleId == profile.UserId);
        if (!allowed)
        {
            throw new ForbiddenException("Only the people on the contract or an administrator can change its tasks and obligations.");
        }
        return contract;
    }

    private async Task<Guid> ValidateAsync(ObligationInput input, Contract contract, CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(input.Description))
            ContractValidator.Add(errors, "description", "Description is required.");
        if (input.FrequencyMonths is not null && (input.FrequencyMonths.Value < 1 || input.FrequencyMonths.Value > 120))
            ContractValidator.Add(errors, "frequencyMonths", "Frequency must be between 1 and 120 months.");
        if (input.FrequencyMonths is not null && input.DueDate is null)
            ContractValidator.Add(errors, "dueDate", "A recurring task or obligation needs a first due date.");

        if (input.Status is not null && !Enum.IsDefined(typeof(ObligationStatus), input.Status.Value))
            ContractValidator.Add(errors, "status", "Unknown status.");

        var responsibleId = input.ResponsibleId ?? contract.ResponsibleId ?? contract.OwnerId;
        var responsible = await AccessProfileLoader.LoadAsync(_db, responsibleId, cancellationToken);
        if (responsible is null)
            ContractValidator.Add(errors, "responsibleId", "Unknown or inactive user.");
        else if (!ContractAccessRules.CanRead(responsible, contract))
            ContractValidator.Add(errors, "responsibleId",
                "This user cannot see the contract, so they could not complete the task or obligation. Choose someone with access, or make them responsible on the contract first.");

        if (errors.Count > 0)
        {
            throw new InputValidationException(errors);
        }
        return responsibleId;
    }

    public async Task<ObligationDto> CreateAsync(Guid contractId, ObligationInput input, CancellationToken cancellationToken = default)
    {
        var contract = await RequireManageAsync(contractId, null, cancellationToken);
        var responsibleId = await ValidateAsync(input, contract, cancellationToken);
        var obligation = new Obligation
        {
            Id = Guid.NewGuid(),
            ContractId = contract.Id,
            Description = input.Description!.Trim(),
            DueDate = input.DueDate,
            FrequencyMonths = input.FrequencyMonths,
            ResponsibleId = responsibleId,
            Status = ObligationStatus.Open
        };
        _db.Obligations.Add(obligation);
        _audit.Record("obligation.created", "Added task or obligation: " + obligation.Description, contract.Id);
        await _db.SaveChangesAsync(cancellationToken);
        var reference = await ReferenceData.LoadAsync(_db, cancellationToken);
        return ContractQueryService.ToObligationDto(obligation, reference);
    }

    private async Task<Obligation> FindAsync(Guid obligationId, CancellationToken cancellationToken)
    {
        var obligation = await _db.Obligations.FirstOrDefaultAsync(o => o.Id == obligationId, cancellationToken);
        if (obligation is null)
        {
            throw new NotFoundException("Task or obligation not found.");
        }
        return obligation;
    }

    public async Task<ObligationDto> UpdateAsync(Guid obligationId, ObligationInput input, CancellationToken cancellationToken = default)
    {
        var obligation = await FindAsync(obligationId, cancellationToken);
        var contract = await RequireManageAsync(obligation.ContractId, obligation, cancellationToken);
        var responsibleId = await ValidateAsync(input, contract, cancellationToken);
        obligation.Description = input.Description!.Trim();
        obligation.DueDate = input.DueDate;
        obligation.FrequencyMonths = input.FrequencyMonths;
        obligation.ResponsibleId = responsibleId;
        if (input.Status is not null)
        {
            obligation.Status = input.Status.Value;
        }
        _audit.Record("obligation.updated", "Updated task or obligation: " + obligation.Description, contract.Id);
        await _db.SaveChangesAsync(cancellationToken);
        var reference = await ReferenceData.LoadAsync(_db, cancellationToken);
        return ContractQueryService.ToObligationDto(obligation, reference);
    }

    public async Task DeleteAsync(Guid obligationId, CancellationToken cancellationToken = default)
    {
        var obligation = await FindAsync(obligationId, cancellationToken);
        var contract = await RequireManageAsync(obligation.ContractId, obligation, cancellationToken);
        var reminders = await _db.Reminders.Where(r => r.ObligationId == obligationId).ToListAsync(cancellationToken);
        _db.Reminders.RemoveRange(reminders);
        _db.ObligationCompletions.RemoveRange(await _db.ObligationCompletions.Where(h => h.ObligationId == obligationId).ToListAsync(cancellationToken));
        _db.Obligations.Remove(obligation);
        _audit.Record("obligation.deleted", "Deleted task or obligation: " + obligation.Description, contract.Id);
        await _db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Marks done. A recurring obligation stays open and moves its due date one period forward.
    /// December 2026: every completion is kept as a history row with an optional note.
    /// </summary>
    public async Task<ObligationDto> CompleteAsync(Guid obligationId, string? note = null, CancellationToken cancellationToken = default)
    {
        var cleanNote = CleanNote(note);
        var obligation = await FindAsync(obligationId, cancellationToken);
        var contract = await RequireManageAsync(obligation.ContractId, obligation, cancellationToken);
        await CompleteTrackedAsync(obligation, contract, cleanNote, cancellationToken);
        await _db.SaveChangesAsync(cancellationToken);
        var reference = await ReferenceData.LoadAsync(_db, cancellationToken);
        return ContractQueryService.ToObligationDto(obligation, reference);
    }

    public Task<ObligationDto> CompleteAsync(Guid obligationId, CancellationToken cancellationToken) =>
        CompleteAsync(obligationId, null, cancellationToken);

    /// <summary>The checks and the change of one completion, without saving (bulk completes call it per row).</summary>
    internal async Task CompleteTrackedAsync(Obligation obligation, Contract contract, string? note, CancellationToken cancellationToken)
    {
        if (obligation.Status == ObligationStatus.Done)
        {
            throw new ConflictException("This task or obligation is already done.");
        }
        var profile = await _currentUser.GetProfileAsync(cancellationToken);
        var dueDate = obligation.DueDate;
        ObligationRules.Complete(obligation, _clock.UtcNow);
        _db.ObligationCompletions.Add(new ObligationCompletion
        {
            Id = Guid.NewGuid(),
            ObligationId = obligation.Id,
            ContractId = obligation.ContractId,
            DueDate = dueDate,
            CompletedAt = _clock.UtcNow,
            CompletedById = profile.UserId,
            Note = note
        });
        _audit.Record("obligation.completed",
            "Completed task or obligation: " + obligation.Description + (note is null ? "" : ". Note: " + note), contract.Id);
    }

    /// <summary>December 2026: who completed it, when, and the note, newest first.</summary>
    public async Task<List<ObligationCompletionDto>> HistoryAsync(Guid obligationId, CancellationToken cancellationToken = default)
    {
        var obligation = await FindAsync(obligationId, cancellationToken);
        await _access.GetReadableAsync(obligation.ContractId, false, cancellationToken);
        var reference = await ReferenceData.LoadAsync(_db, cancellationToken);
        var rows = await _db.ObligationCompletions.AsNoTracking().Where(h => h.ObligationId == obligationId).ToListAsync(cancellationToken);
        return rows
            .OrderByDescending(h => h.CompletedAt)
            .Select(h => new ObligationCompletionDto
            {
                Id = h.Id,
                DueDate = h.DueDate,
                CompletedAt = h.CompletedAt,
                CompletedByName = reference.UserName(h.CompletedById),
                Note = h.Note
            })
            .ToList();
    }

    internal Task<Contract> RequireManagePublicAsync(Guid contractId, Obligation obligation, CancellationToken cancellationToken) =>
        RequireManageAsync(contractId, obligation, cancellationToken);

    internal Task<Guid> ValidateResponsibleAsync(Guid responsibleId, Contract contract, CancellationToken cancellationToken) =>
        ValidateAsync(new ObligationInput { Description = "x", ResponsibleId = responsibleId }, contract, cancellationToken);

    public static string? CleanNote(string? note)
    {
        var trimmed = note?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }
        if (trimmed.Length > 1000)
        {
            throw new InputValidationException("note", "The note can be at most 1000 characters.");
        }
        return trimmed;
    }
}

public static class ObligationRules
{
    public static void Complete(Obligation obligation, DateTime nowUtc)
    {
        obligation.LastCompletedAt = nowUtc;
        if (obligation.FrequencyMonths is > 0 && obligation.DueDate is not null)
        {
            obligation.DueDate = obligation.DueDate.Value.AddMonths(obligation.FrequencyMonths.Value);
            obligation.Status = ObligationStatus.Open;
        }
        else
        {
            obligation.Status = ObligationStatus.Done;
        }
    }
}

public class LinkService
{
    private readonly IAppDbContext _db;
    private readonly IContractAccessService _access;
    private readonly AuditService _audit;

    public LinkService(IAppDbContext db, IContractAccessService access, AuditService audit)
    {
        _db = db;
        _access = access;
        _audit = audit;
    }

    public async Task<LinkDto> CreateAsync(Guid contractId, LinkInput input, CancellationToken cancellationToken = default)
    {
        var from = await _access.GetEditableAsync(contractId, cancellationToken);
        if (input.ToContractId is null)
        {
            throw new InputValidationException("toContractId", "Choose the contract to link to.");
        }
        if (input.Kind is null)
        {
            throw new InputValidationException("kind", "Choose the kind of link.");
        }
        var toId = input.ToContractId.Value;
        if (toId == from.Id)
        {
            throw new InputValidationException("toContractId", "A contract cannot be linked to itself.");
        }
        var to = await _access.GetReadableAsync(toId, false, cancellationToken);
        var kind = input.Kind.Value;
        if (!Enum.IsDefined(typeof(LinkKind), kind))
        {
            throw new InputValidationException("kind", "Choose the kind of link.");
        }
        var fromId = from.Id;
        var exists = await _db.ContractLinks.AnyAsync(l => l.FromId == fromId && l.ToId == toId && l.Kind == kind, cancellationToken);
        if (exists)
        {
            throw new ConflictException("This link already exists.", ProblemTypes.Duplicate);
        }
        var link = new ContractLink { Id = Guid.NewGuid(), FromId = from.Id, ToId = to.Id, Kind = kind };
        _db.ContractLinks.Add(link);
        // The other contract's number is left out: readers of this contract may not be allowed to see it.
        _audit.Record("link.created", "Linked to another contract (" + kind + ")", from.Id);
        await _db.SaveChangesAsync(cancellationToken);
        return new LinkDto { Id = link.Id, ContractId = to.Id, Title = to.Title, Kind = kind.ToString(), Direction = "out" };
    }

    public async Task DeleteAsync(Guid linkId, CancellationToken cancellationToken = default)
    {
        var link = await _db.ContractLinks.FirstOrDefaultAsync(l => l.Id == linkId, cancellationToken);
        if (link is null)
        {
            throw new NotFoundException("Link not found.");
        }
        var from = await _access.GetEditableAsync(link.FromId, cancellationToken);
        _db.ContractLinks.Remove(link);
        _audit.Record("link.deleted", "Removed a link (" + link.Kind + ")", from.Id);
        await _db.SaveChangesAsync(cancellationToken);
    }
}

public sealed record DocumentContent(Stream Stream, string FileName, string ContentType);

/// <summary>
/// SharePoint hardening: tells the administrators about a storage problem with rows in the
/// notification outbox (kind StorageProblem) and in-app notifications. Adds to the unit of work.
/// </summary>
public static class StorageAlerts
{
    public const string Event = "StorageProblem";

    public static async Task NotifyAdminsAsync(IAppDbContext db, Contract? contract, string text, CancellationToken cancellationToken = default)
    {
        var users = await db.Users.AsNoTracking().Where(u => u.IsActive).ToListAsync(cancellationToken);
        var now = DateTime.UtcNow;
        foreach (var admin in users.Where(u => (u.Roles & AppRole.Admin) == AppRole.Admin))
        {
            db.OutboxMessages.Add(new OutboxMessage
            {
                Id = Guid.NewGuid(),
                CreatedAt = now,
                RecipientId = admin.Id,
                RecipientEmail = admin.Email,
                Kind = Event,
                Subject = "Storage problem" + (contract is null ? "" : ": " + contract.ContractNo),
                Body = text,
                ContractId = contract?.Id
            });
            db.Notifications.Add(new InAppNotification
            {
                Id = Guid.NewGuid(),
                UserId = admin.Id,
                Event = Event,
                Title = "Storage problem" + (contract is null ? "" : ": " + contract.ContractNo),
                Body = text,
                ContractId = contract?.Id,
                Link = "/settings/storage",
                CreatedAt = now
            });
        }
    }
}

public class DocumentService
{
    private readonly IAppDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IContractAccessService _access;
    private readonly IDocumentStore _store;
    private readonly DocumentWriter _writer;
    private readonly AuditService _audit;
    private readonly DocumentTextIndexer? _indexer;
    private readonly DocumentMetadataSync? _metadata;

    public DocumentService(
        IAppDbContext db, ICurrentUser currentUser, IContractAccessService access, IDocumentStore store,
        DocumentWriter writer, AuditService audit, DocumentTextIndexer? indexer = null, DocumentMetadataSync? metadata = null)
    {
        _metadata = metadata;
        _db = db;
        _currentUser = currentUser;
        _access = access;
        _store = store;
        _writer = writer;
        _audit = audit;
        _indexer = indexer;
    }

    public Task<DocumentDto> UploadAsync(Guid contractId, string fileName, string? kind, Stream content, CancellationToken cancellationToken = default) =>
        UploadAsync(contractId, fileName, new DocumentUploadInput { Kind = kind }, content, cancellationToken);

    /// <summary>
    /// December 2026: a new document, or a new version of one that is on the record (input.SeriesId).
    /// Everyone who can see the record may upload. From submission on, a new main document and a new
    /// version of the main document or of an appendix change what was approved: they are audited as
    /// such, and a new version needs a change note.
    /// </summary>
    public async Task<DocumentDto> UploadAsync(Guid contractId, string fileName, DocumentUploadInput input, Stream content, CancellationToken cancellationToken = default)
    {
        var contract = await _access.GetReadableAsync(contractId, true, cancellationToken);
        var profile = await _currentUser.GetProfileAsync(cancellationToken);
        // December 2026 (owner decision): everyone who can see the record may add documents and new
        // versions; GetReadableAsync has already refused everyone else.

        var version = new DocumentVersionInput { RejectDuplicate = true };
        var name = DocumentWriter.SafeFileName(fileName);
        var contractKey = contract.Id;
        DocumentKind documentKind;
        ContractDocument? head = null;
        if (!string.IsNullOrWhiteSpace(input.SeriesId))
        {
            if (!Guid.TryParse(input.SeriesId.Trim(), out var seriesId))
            {
                throw new InputValidationException("seriesId", "Unknown document.");
            }
            head = await _db.Documents.AsNoTracking()
                .Where(d => d.ContractId == contractKey && d.SeriesId == seriesId)
                .OrderByDescending(d => d.Version)
                .FirstOrDefaultAsync(cancellationToken)
                ?? throw new InputValidationException("seriesId", "The document to add a version to is not on this record.");
            if (string.IsNullOrWhiteSpace(input.ChangeNote))
            {
                throw new InputValidationException("changeNote", "Say in a line what changed in this version.");
            }
        }
        else
        {
            // Without a chosen document, a file name that is already on the record is a new version
            // of that document (as before version control); the change note then says so.
            head = await _db.Documents.AsNoTracking()
                .Where(d => d.ContractId == contractKey && d.Name == name)
                .OrderByDescending(d => d.Version)
                .FirstOrDefaultAsync(cancellationToken);
            if (head is not null && string.IsNullOrWhiteSpace(input.ChangeNote))
            {
                version.ChangeNote = "Uploaded again under the same file name";
            }
        }
        if (head is not null)
        {
            if (head.Kind == DocumentKind.ApprovalLog)
            {
                throw new InputValidationException("seriesId", "Approval logs are created by the system.");
            }
            documentKind = head.Kind;
            // Rows from before the start-up backfill have no series yet: the writer finds them by name.
            version.SeriesId = head.SeriesId;
        }
        else
        {
            documentKind = DocumentKind.Other;
            if (!string.IsNullOrWhiteSpace(input.Kind) && !Enum.TryParse(input.Kind.Trim(), true, out documentKind))
            {
                throw new InputValidationException("kind", "Unknown document kind.");
            }
            if (!Enum.IsDefined(typeof(DocumentKind), documentKind))
            {
                throw new InputValidationException("kind", "Unknown document kind.");
            }
            if (documentKind == DocumentKind.ApprovalLog)
            {
                throw new InputValidationException("kind", "Approval logs are created by the system.");
            }
            version.Number = input.Number;
            version.Title = input.Title;
            if (!string.IsNullOrWhiteSpace(input.AmendsSeriesId))
            {
                if (!Guid.TryParse(input.AmendsSeriesId.Trim(), out var amends))
                {
                    throw new InputValidationException("amendsSeriesId", "Unknown document.");
                }
                version.AmendsSeriesId = documentKind == DocumentKind.Amendment ? amends : null;
            }
        }
        if (!string.IsNullOrWhiteSpace(input.Status))
        {
            if (!Enum.TryParse<DocumentVersionStatus>(input.Status.Trim(), true, out var status) || !Enum.IsDefined(typeof(DocumentVersionStatus), status))
            {
                throw new InputValidationException("status", "Choose Draft, Final or Signed.");
            }
            version.Status = status;
        }
        if (!string.IsNullOrWhiteSpace(input.ValidFrom))
        {
            if (!DateOnly.TryParseExact(input.ValidFrom.Trim(), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var validFrom))
            {
                throw new InputValidationException("validFrom", "Enter a date.");
            }
            version.ValidFrom = validFrom;
        }
        if (!string.IsNullOrWhiteSpace(input.ChangeNote))
        {
            var note = input.ChangeNote.Trim();
            if (note.Length > 500)
            {
                throw new InputValidationException("changeNote", "Keep the change note under 500 characters.");
            }
            version.ChangeNote = note;
        }

        // M6: size, allowlisted type and matching content.
        var bytes = await ReadLimitedAsync(content, FileTypeRules.MaxDocumentBytes, cancellationToken);
        FileTypeRules.Validate(name, bytes);

        // From submission on, a new main document or a new version of the main document or of an
        // appendix changes what was approved: anyone who can see the record may do it (owner decision,
        // December 2026), but a new version needs a reason and both are recorded as a change to approved terms.
        var changesApproved = false;
        if (ApprovedTerms.AppliesTo(contract.Status))
        {
            changesApproved = head is null
                ? documentKind == DocumentKind.Main
                : documentKind == DocumentKind.Main || documentKind == DocumentKind.Appendix;
            // A new version of an approved document needs a reason; a first main document does not replace anything.
            if (changesApproved && head is not null && string.IsNullOrWhiteSpace(version.ChangeNote))
            {
                throw new InputValidationException("changeNote", "Say why the approved document is changed. The reason is kept in the audit log.");
            }
        }
        if (head is null && documentKind == DocumentKind.Main
            && await _db.Documents.AsNoTracking().AnyAsync(d => d.ContractId == contractKey && d.Kind == DocumentKind.Main, cancellationToken))
        {
            throw new InputValidationException("kind", "The record already has a main document. Upload the file as a new version of it.");
        }

        var document = await _writer.AddAsync(contract, name, documentKind, bytes, profile.UserId, version, cancellationToken);
        _audit.Record("document.uploaded",
            "Uploaded " + document.Name + " as " + DocumentVersioning.Label(document) + " v" + document.Version + " (" + document.Status + ")"
                + (document.ChangeNote is null ? "" : ": " + document.ChangeNote),
            contract.Id);
        if (changesApproved)
        {
            _audit.Record("contract.approved-terms-changed",
                profile.Name + " added " + DocumentVersioning.Label(document) + " v" + document.Version + " (" + document.Name + ") after submission (status "
                    + contract.Status + ")." + (document.ChangeNote is null ? "" : " Reason: " + document.ChangeNote),
                contract.Id);
        }
        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // The unique indexes on (contract, name, version) and (contract, set number): two uploads at the same moment.
            _db.DiscardChanges();
            throw new ConflictException("Another file was added to this record at the same time. Try again.", ProblemTypes.Stale);
        }
        if (_indexer is not null)
        {
            // Release 3: text for search, extracted with the bounded extractor. Best effort: the
            // backfill job retries documents that have no text row.
            try
            {
                await _indexer.IndexAsync(document, bytes, cancellationToken);
                await _db.SaveChangesAsync(cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _db.DiscardChanges();
            }
        }
        if (_metadata is not null)
        {
            // The version columns and the Superseded folder in SharePoint. Best effort: the
            // UploadCleanup job writes what is still to do.
            try
            {
                await _metadata.SyncContractAsync(contract.Id, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _db.DiscardChanges();
            }
        }
        return DocumentMapping.ToDto(document, profile.Name);
    }

    /// <summary>GET contracts/{id}/document-sets: the snapshots of the record, newest first.</summary>
    public async Task<List<DocumentSetDto>> GetSetsAsync(Guid contractId, CancellationToken cancellationToken = default)
    {
        var contract = await _access.GetReadableAsync(contractId, false, cancellationToken);
        var contractKey = contract.Id;
        var sets = await _db.DocumentSets.AsNoTracking().Where(s => s.ContractId == contractKey).ToListAsync(cancellationToken);
        var userIds = sets.Where(s => s.CreatedById.HasValue).Select(s => s.CreatedById!.Value).Distinct().ToList();
        var names = await _db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.Name, cancellationToken);
        return sets
            .OrderByDescending(s => s.Number)
            .Select(s => new DocumentSetDto
            {
                Id = s.Id,
                Number = s.Number,
                CreatedAt = s.CreatedAt,
                CreatedBy = s.CreatedById is Guid by && names.TryGetValue(by, out var n) ? n : "System",
                Reason = s.Reason,
                IsBaseline = s.IsBaseline,
                Note = s.Note,
                Items = JsonDefaults.ReadList<DocumentSetItem>(s.ItemsJson).Select(DocumentMapping.ToItemDto).ToList()
            })
            .ToList();
    }

    /// <summary>GET contracts/{id}/documents/valid?asAt=: the version of each document that applied on a date.</summary>
    public async Task<List<DocumentDto>> GetValidAsAtAsync(Guid contractId, DateOnly asAt, CancellationToken cancellationToken = default)
    {
        var contract = await _access.GetReadableAsync(contractId, false, cancellationToken);
        var contractKey = contract.Id;
        var documents = await _db.Documents.AsNoTracking().Where(d => d.ContractId == contractKey).ToListAsync(cancellationToken);
        var valid = DocumentVersioning.ValidAsAt(documents, asAt);
        var userIds = valid.Where(d => d.UploadedById.HasValue).Select(d => d.UploadedById!.Value).Distinct().ToList();
        var names = await _db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.Name, cancellationToken);
        return valid
            .Select(d => DocumentMapping.ToDto(d, d.UploadedById is Guid by && names.TryGetValue(by, out var n) ? n : "System"))
            .ToList();
    }

    private static async Task<byte[]> ReadLimitedAsync(Stream content, long maxBytes, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        while (true)
        {
            var read = await content.ReadAsync(chunk.AsMemory(0, chunk.Length), cancellationToken);
            if (read <= 0)
            {
                break;
            }
            if (buffer.Length + read > maxBytes)
            {
                throw new InputValidationException("file", "The file is larger than 25 MB.");
            }
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }

    public async Task<DocumentContent> OpenAsync(Guid documentId, CancellationToken cancellationToken = default)
    {
        var document = await _db.Documents.AsNoTracking().FirstOrDefaultAsync(d => d.Id == documentId, cancellationToken);
        if (document is null)
        {
            throw new NotFoundException("Document not found.");
        }
        // Access to a file follows access to its contract.
        var contract = await _access.GetReadableAsync(document.ContractId, false, cancellationToken);
        Stream stream;
        try
        {
            stream = await _store.OpenReadAsync(document.StoreKey, cancellationToken);
        }
        catch (Exception ex) when (ex is FileNotFoundException || ex is StorageFileMissingException)
        {
            // The row exists but the file is gone: record it (once per document version) so the
            // administrators see it in the audit log and the reconciliation report, and answer 404 file-missing.
            var text = "The file of " + document.Name + " (v" + document.Version + ") is missing from storage";
            var contractKey = contract.Id;
            var known = await _db.AuditEvents.AsNoTracking()
                .AnyAsync(e => e.ContractId == contractKey && e.Action == "storage.file-missing" && e.Text == text, cancellationToken);
            if (!known)
            {
                _audit.Record("storage.file-missing", text, contract.Id);
                await StorageAlerts.NotifyAdminsAsync(_db, contract, text + ". Contract " + contract.ContractNo + ".", cancellationToken);
                await _db.SaveChangesAsync(cancellationToken);
            }
            throw new StorageFileMissingException(document.StoreKey);
        }
        _audit.Record("document.opened", "Opened " + document.Name, contract.Id);
        await _db.SaveChangesAsync(cancellationToken);
        return new DocumentContent(stream, document.Name, DocumentWriter.ContentTypeFor(document.Name));
    }
}

public class IntakeService
{
    public const long MaxUploadBytes = 25 * 1024 * 1024;

    private static readonly string[] AllowedExtensions = { ".pdf", ".docx" };

    private readonly IAppDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IClock _clock;
    private readonly IContractAnalyzer _analyzer;
    private readonly ITemplateEngine _templates;
    private readonly AuditService _audit;
    private readonly IContractAccessService? _access;

    public IntakeService(
        IAppDbContext db, ICurrentUser currentUser, IClock clock, IContractAnalyzer analyzer,
        ITemplateEngine templates, AuditService audit, IContractAccessService? access = null)
    {
        _db = db;
        _currentUser = currentUser;
        _clock = clock;
        _analyzer = analyzer;
        _templates = templates;
        _audit = audit;
        _access = access;
    }

    internal async Task<AccessProfile> RequireCreatorAsync(CancellationToken cancellationToken)
    {
        var profile = await _currentUser.GetProfileAsync(cancellationToken);
        if (!ContractAccessRules.CanCreate(profile))
        {
            throw new ForbiddenException("You need the contract owner role to create contracts.");
        }
        return profile;
    }

    public async Task<ExtractResultDto> ExtractAsync(string fileName, byte[] content, CancellationToken cancellationToken = default)
    {
        var profile = await RequireCreatorAsync(cancellationToken);
        return await AnalyzeAndStageAsync(profile, fileName, content, null, cancellationToken);
    }

    /// <summary>
    /// Checks and reads one uploaded file and keeps it as a pending upload (with its analysis and
    /// text) until a record is saved. December 2026: <paramref name="batchId"/> puts it in an upload batch.
    /// </summary>
    internal async Task<ExtractResultDto> AnalyzeAndStageAsync(
        AccessProfile profile, string fileName, byte[] content, Guid? batchId, CancellationToken cancellationToken)
    {
        var name = DocumentWriter.SafeFileName(fileName);
        var extension = Path.GetExtension(name).ToLowerInvariant();
        if (!AllowedExtensions.Contains(extension))
        {
            throw new InputValidationException("file", "Upload a PDF or a Word document (.docx).");
        }
        if (content.Length > 0 && content.LongLength <= MaxUploadBytes && !FileTypeRules.ContentMatches(name, content))
        {
            throw new InputValidationException("file", "The content of the file does not match its file type.");
        }
        var creatorId = profile.UserId;
        var pending = await _db.PendingUploads.CountAsync(u => u.CreatedById == creatorId, cancellationToken);
        if (pending >= ContractCommandService.MaxPendingUploadsPerUser)
        {
            throw new InputValidationException("file",
                "You have too many uploaded files that are not attached to a contract yet. Finish or discard a draft or an upload batch first; unused uploads are removed after 7 days.");
        }
        if (content.Length == 0)
        {
            throw new InputValidationException("file", "The file is empty.");
        }
        if (content.LongLength > MaxUploadBytes)
        {
            throw new InputValidationException("file", "The file is larger than 25 MB.");
        }

        var analysis = await _analyzer.AnalyzeAsync(name, content, cancellationToken);
        var settings = await AppSettingsStore.LoadAsync(_db, cancellationToken);
        if (!settings.Features.AiSuggestions)
        {
            // Release 3 feature toggle: the file is kept and read (search, OCR, its role in a batch),
            // but no fields, summary or deviations are suggested.
            analysis.Suggestions.Clear();
            analysis.Deviations.Clear();
            analysis.Summary = "";
            analysis.Note = "AI suggestions are turned off";
        }
        await DropOwnCounterpartyAsync(analysis, cancellationToken);
        var hash = SignatureService.Sha256Hex(content);
        var upload = new PendingUpload
        {
            Id = Guid.NewGuid(),
            FileName = name,
            Size = content.LongLength,
            Content = content,
            Summary = string.IsNullOrWhiteSpace(analysis.Summary) ? null : analysis.Summary,
            DeviationsJson = JsonDefaults.Write(analysis.Deviations),
            CreatedById = profile.UserId,
            CreatedAt = _clock.UtcNow,
            BatchId = batchId,
            ExtractedText = string.IsNullOrEmpty(analysis.Text) ? null : analysis.Text,
            ContentHash = hash
        };
        var result = new ExtractResultDto
        {
            UploadId = upload.Id,
            FileName = name,
            Size = upload.Size,
            Pages = analysis.Pages,
            Suggestions = analysis.Suggestions,
            Summary = analysis.Summary,
            Deviations = analysis.Deviations,
            Note = analysis.Note,
            Role = analysis.Role,
            Ocr = analysis.Ocr,
            Duplicate = await FindDuplicateAsync(hash, cancellationToken)
        };
        upload.AnalysisJson = JsonDefaults.Write(result);
        _db.PendingUploads.Add(upload);
        _audit.Record("intake.extracted", "Analyzed uploaded file " + name + (analysis.Ocr ? " (text recognition)" : ""));
        await _db.SaveChangesAsync(cancellationToken);
        return result;
    }

    /// <summary>
    /// December 2026: the counterparty is never one of the group's own legal entities. If the
    /// suggestion is one, the next party the text names takes its place, or the suggestion goes.
    /// </summary>
    private async Task DropOwnCounterpartyAsync(ContractAnalysis analysis, CancellationToken cancellationToken)
    {
        var suggestion = analysis.Suggestions.FirstOrDefault(s => s.Field == "counterpartyName");
        if (suggestion is null)
        {
            return;
        }
        var own = await _db.LegalEntities.AsNoTracking().Select(e => e.Name).ToListAsync(cancellationToken);
        if (!HeuristicExtraction.IsOwnName(suggestion.Value, own))
        {
            return;
        }
        var other = analysis.Parties.FirstOrDefault(p => !HeuristicExtraction.IsOwnName(p, own));
        if (other is null)
        {
            analysis.Suggestions.Remove(suggestion);
        }
        else
        {
            suggestion.Value = other;
        }
    }

    /// <summary>A stored document with the same content, on a record the user can see.</summary>
    private async Task<DuplicateDto?> FindDuplicateAsync(string hash, CancellationToken cancellationToken)
    {
        if (_access is null)
        {
            return null;
        }
        var visible = await _access.FilterAsync(_db.Contracts.AsNoTracking(), cancellationToken);
        return await _db.Documents.AsNoTracking()
            .Where(d => d.ContentHash == hash)
            .Join(visible, d => d.ContractId, c => c.Id, (d, c) => new DuplicateDto
            {
                ContractId = c.Id,
                ContractNo = c.ContractNo,
                Title = c.Title,
                DocumentName = d.Name
            })
            .FirstOrDefaultAsync(cancellationToken);
    }

    public static TemplateDto ToDto(ContractTemplate template) => TemplateCatalog.ToDto(template);

    /// <summary>Release 4: active templates in active categories, by category order then name (see TemplateCatalogService.ListAsync).</summary>
    public async Task<List<TemplateDto>> GetTemplatesAsync(CancellationToken cancellationToken = default)
    {
        return await new TemplateCatalogService(_db, _currentUser, _audit).ListAsync(null, null, null, null, cancellationToken);
    }

    public async Task<FromTemplateResultDto> FromTemplateAsync(FromTemplateInput input, CancellationToken cancellationToken = default)
    {
        var profile = await RequireCreatorAsync(cancellationToken);
        if (input.TemplateId is null)
        {
            throw new InputValidationException("templateId", "Choose a template.");
        }
        var templateId = input.TemplateId.Value;
        var template = await _db.Templates.AsNoTracking().FirstOrDefaultAsync(t => t.Id == templateId, cancellationToken);
        if (template is null || !template.IsActive)
        {
            throw new NotFoundException("Template not found.");
        }

        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (input.Fields is not null)
        {
            foreach (var pair in input.Fields)
            {
                fields[pair.Key] = pair.Value ?? "";
            }
        }
        // Release 5: the values come from the placeholder registry (form values, the rows behind
        // the ids the form sent, calculated fields); the engine fills dotted keys and old aliases alike.
        var values = await new TemplateFieldService(_db, _currentUser, _clock).BuildValuesAsync(fields, cancellationToken);
        var filled = _templates.Fill(template.Content, values);

        var title = fields.TryGetValue("title", out var value) && !string.IsNullOrWhiteSpace(value) ? value : template.Name;
        var fileName = DocumentWriter.SafeFileName(title + " (draft).docx");
        var upload = new PendingUpload
        {
            Id = Guid.NewGuid(),
            FileName = fileName,
            Size = filled.LongLength,
            Content = filled,
            CreatedById = profile.UserId,
            CreatedAt = _clock.UtcNow
        };
        _db.PendingUploads.Add(upload);
        _audit.Record("intake.template", "Created a draft from template " + template.Name);
        await _db.SaveChangesAsync(cancellationToken);
        return new FromTemplateResultDto { UploadId = upload.Id, FileName = fileName };
    }
}
