using Dafa.Contracts.Core.Abstractions;
using Dafa.Contracts.Core.Common;
using Microsoft.EntityFrameworkCore;
using Dafa.Contracts.Core.Domain;

namespace Dafa.Contracts.Core.Services;

/// <summary>What the uploader says about a new document version (December 2026, document version control).</summary>
public sealed class DocumentVersionInput
{
    /// <summary>The logical document to add a version to. Null = a new document.</summary>
    public Guid? SeriesId { get; set; }
    /// <summary>Appendix or amendment number of a new document. Null = the next free number.</summary>
    public int? Number { get; set; }
    /// <summary>Title of a new document. Null = taken from the file name.</summary>
    public string? Title { get; set; }
    public DocumentVersionStatus? Status { get; set; }
    public DateOnly? ValidFrom { get; set; }
    public string? ChangeNote { get; set; }
    /// <summary>For a new amendment: the document it amends.</summary>
    public Guid? AmendsSeriesId { get; set; }
    /// <summary>Refuse a file whose bytes are already on the record.</summary>
    public bool RejectDuplicate { get; set; }
    /// <summary>Reason of the document set snapshot (default Upload / NewVersion / Amendment).</summary>
    public string? SetReason { get; set; }
    public string? SetNote { get; set; }
}

/// <summary>Labels, names and snapshots of document versions, shared by the writer, the queries, the backfill and the store metadata.</summary>
public static class DocumentVersioning
{
    /// <summary>Appendices and amendments are numbered per record.</summary>
    public static bool IsNumbered(DocumentKind kind) => kind == DocumentKind.Appendix || kind == DocumentKind.Amendment;

    public static string KindLabel(DocumentKind kind) => kind switch
    {
        DocumentKind.Main => "Main document",
        DocumentKind.Appendix => "Appendix",
        DocumentKind.Amendment => "Amendment",
        DocumentKind.ApprovalLog => "Approval log",
        _ => "Other"
    };

    /// <summary>"Main document – Supply agreement", "Appendix 3 – SLA", "Amendment 1 – Price change", "Approval log".</summary>
    public static string Label(DocumentKind kind, int? number, string? title)
    {
        var head = KindLabel(kind) + (IsNumbered(kind) && number.HasValue ? " " + number.Value : "");
        if (kind == DocumentKind.ApprovalLog || string.IsNullOrWhiteSpace(title))
        {
            return head;
        }
        return kind == DocumentKind.Other ? title! : head + " \u2013 " + title;
    }

    public static string Label(ContractDocument document) =>
        Label(document.Kind, document.Number, document.Title ?? TitleFromFileName(document.Name));

    /// <summary>Draft, Final, Signed, or Superseded when a later version applies.</summary>
    public static string StatusLabel(ContractDocument document) =>
        document.IsCurrent ? document.Status.ToString() : "Superseded";

    public static string? CleanTitle(string? title)
    {
        var value = (title ?? "").Trim();
        if (value.Length == 0)
        {
            return null;
        }
        return value.Length > 200 ? value.Substring(0, 200).Trim() : value;
    }

    private static readonly System.Text.RegularExpressions.Regex NumberedName = new(
        @"^\s*(?:appendix|annex|bilag|amendment|till\u00e6g)\s*(\d{1,3})\s*(?:[-\u2013\u2014:.]\s*)?(.*)$",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>"Appendix 2 – price list 2026.pdf" -> (2, "price list 2026"); no number in the name -> (null, null).</summary>
    public static (int? Number, string? Title) ParseNumberedName(string fileName)
    {
        var match = NumberedName.Match(Path.GetFileNameWithoutExtension(fileName ?? ""));
        if (!match.Success || !int.TryParse(match.Groups[1].Value, out var number) || number < 1)
        {
            return (null, null);
        }
        var title = match.Groups[2].Value.Trim();
        return (number, title.Length == 0 ? null : CleanTitle(title));
    }

    /// <summary>"SLA v2 final.pdf" -> "SLA v2 final".</summary>
    public static string TitleFromFileName(string fileName)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName ?? "").Trim();
        return stem.Length == 0 ? "Document" : stem.Length > 200 ? stem.Substring(0, 200).Trim() : stem;
    }

    /// <summary>
    /// The file name in the store, before the store adds the version: "C-2026-0012 – Appendix 03 – SLA.pdf"
    /// (the SharePoint store makes version 2 "C-2026-0012 – Appendix 03 – SLA v2.pdf").
    /// </summary>
    public static string StoredBaseName(string contractNo, DocumentKind kind, int? number, string? title, string fileName)
    {
        var extension = Path.GetExtension(fileName ?? "");
        var head = KindLabel(kind) + (IsNumbered(kind) && number.HasValue ? " " + number.Value.ToString("00") : "");
        var cleanTitle = string.IsNullOrWhiteSpace(title) ? null : title!.Trim();
        if (cleanTitle is not null && cleanTitle.Length > 60)
        {
            cleanTitle = cleanTitle.Substring(0, 60).Trim();
        }
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(contractNo))
        {
            parts.Add(contractNo.Trim());
        }
        if (kind == DocumentKind.Other)
        {
            parts.Add(cleanTitle ?? "Document");
        }
        else
        {
            parts.Add(head);
            if (cleanTitle is not null && kind != DocumentKind.ApprovalLog)
            {
                parts.Add(cleanTitle);
            }
        }
        return DocumentWriter.SafeFileName(string.Join(" \u2013 ", parts) + extension);
    }

    /// <summary>Kind order on the record: main document, appendices, amendments, other, approval logs.</summary>
    public static int KindOrder(DocumentKind kind) => kind switch
    {
        DocumentKind.Main => 0,
        DocumentKind.Appendix => 1,
        DocumentKind.Amendment => 2,
        DocumentKind.Other => 3,
        _ => 4
    };

    /// <summary>The current version of every document of the record, in record order.</summary>
    public static List<DocumentSetItem> Snapshot(IEnumerable<ContractDocument> documents) =>
        documents
            .Where(d => d.IsCurrent)
            .OrderBy(d => KindOrder(d.Kind)).ThenBy(d => d.Number ?? 0).ThenBy(d => d.Title ?? d.Name, StringComparer.OrdinalIgnoreCase)
            .Select(d => new DocumentSetItem
            {
                SeriesId = d.SeriesId ?? d.Id,
                DocumentId = d.Id,
                Kind = d.Kind.ToString(),
                Number = d.Number,
                Title = d.Title ?? TitleFromFileName(d.Name),
                Name = d.Name,
                Version = d.Version,
                Status = d.Status.ToString()
            })
            .ToList();

    /// <summary>When a version takes effect: its valid-from date, else its upload date.</summary>
    public static DateOnly EffectiveFrom(ContractDocument document) =>
        document.ValidFrom ?? DateOnly.FromDateTime(document.UploadedAt);

    /// <summary>
    /// The version of each document that applied on a date: the highest non-draft version that had
    /// taken effect by then. Documents with no such version on that date are left out.
    /// </summary>
    public static List<ContractDocument> ValidAsAt(IEnumerable<ContractDocument> documents, DateOnly date) =>
        documents
            .Where(d => d.Status != DocumentVersionStatus.Draft && EffectiveFrom(d) <= date)
            .GroupBy(d => d.SeriesId ?? d.Id)
            .Select(g => g.OrderByDescending(d => d.Version).First())
            .OrderBy(d => KindOrder(d.Kind)).ThenBy(d => d.Number ?? 0).ThenBy(d => d.Title ?? d.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
}

/// <summary>Document rows to DTOs (December 2026).</summary>
public static class DocumentMapping
{
    public static Dtos.DocumentDto ToDto(ContractDocument d, string uploadedBy) => new()
    {
        Id = d.Id,
        Name = d.Name,
        Kind = d.Kind.ToString(),
        Version = d.Version,
        Size = d.Size,
        UploadedAt = d.UploadedAt,
        UploadedBy = uploadedBy,
        SeriesId = d.SeriesId ?? d.Id,
        Number = d.Number,
        Title = d.Title ?? DocumentVersioning.TitleFromFileName(d.Name),
        Label = DocumentVersioning.Label(d),
        Status = d.Status.ToString(),
        IsCurrent = d.IsCurrent,
        ValidFrom = d.ValidFrom,
        ChangeNote = d.ChangeNote,
        AmendsSeriesId = d.AmendsSeriesId
    };

    public static Dtos.DocumentSetItemDto ToItemDto(DocumentSetItem item)
    {
        var kind = Enum.TryParse<DocumentKind>(item.Kind, out var parsed) ? parsed : DocumentKind.Other;
        return new Dtos.DocumentSetItemDto
        {
            SeriesId = item.SeriesId,
            DocumentId = item.DocumentId,
            Kind = item.Kind,
            Number = item.Number,
            Title = item.Title,
            Label = DocumentVersioning.Label(kind, item.Number, item.Title),
            Name = item.Name,
            Version = item.Version,
            Status = item.Status
        };
    }
}

/// <summary>
/// December 2026: writes the version metadata of stored files (library columns; superseded files
/// to the "Superseded" sub-folder). Rows with StoreMetadataAt = null are to do. Runs after an upload
/// (best effort) and in the UploadCleanup job. Nothing happens on stores without metadata (local disk).
/// </summary>
public class DocumentMetadataSync
{
    public const int DefaultBatch = 200;

    private readonly IAppDbContext _db;
    private readonly IDocumentStore _store;
    private readonly IClock _clock;

    public DocumentMetadataSync(IAppDbContext db, IDocumentStore store, IClock clock)
    {
        _db = db;
        _store = store;
        _clock = clock;
    }

    /// <summary>The columns of one version, by internal column name.</summary>
    public static Dictionary<string, object?> Fields(ContractDocument document, string contractNo, int? setNumber) => new()
    {
        ["DafaDocumentId"] = (document.SeriesId ?? document.Id).ToString(),
        ["DafaRecordNo"] = contractNo,
        ["DafaDocumentType"] = DocumentVersioning.KindLabel(document.Kind),
        ["DafaDocumentNo"] = document.Number,
        ["DafaTitle"] = document.Title ?? DocumentVersioning.TitleFromFileName(document.Name),
        ["DafaVersion"] = document.Version,
        ["DafaStatus"] = DocumentVersioning.StatusLabel(document),
        ["DafaIsCurrent"] = document.IsCurrent,
        ["DafaValidFrom"] = document.ValidFrom,
        ["DafaDocumentSet"] = setNumber
    };

    public Task<int> SyncContractAsync(Guid contractId, CancellationToken cancellationToken = default) =>
        SyncAsync(contractId, DefaultBatch, cancellationToken);

    public Task<int> SyncPendingAsync(int max = DefaultBatch, CancellationToken cancellationToken = default) =>
        SyncAsync(null, max, cancellationToken);

    /// <summary>Returns how many files were brought up to date. Failures are kept on the row and tried again later.</summary>
    private async Task<int> SyncAsync(Guid? contractId, int max, CancellationToken cancellationToken)
    {
        var query = _db.Documents.Where(d => d.StoreMetadataAt == null && d.ItemId != null && d.DriveId != null && d.SeriesId != null);
        if (contractId is Guid only)
        {
            query = query.Where(d => d.ContractId == only);
        }
        var pending = await query.OrderBy(d => d.UploadedAt).Take(max).ToListAsync(cancellationToken);
        if (pending.Count == 0)
        {
            return 0;
        }
        var contractIds = pending.Select(d => d.ContractId).Distinct().ToList();
        var contracts = await _db.Contracts.AsNoTracking().Where(c => contractIds.Contains(c.Id))
            .Select(c => new { c.Id, c.ContractNo, c.StoreFolderId }).ToDictionaryAsync(c => c.Id, cancellationToken);
        var sets = await _db.DocumentSets.AsNoTracking().Where(s => contractIds.Contains(s.ContractId)).ToListAsync(cancellationToken);
        // The newest set each version is part of.
        var setOf = new Dictionary<Guid, int>();
        foreach (var set in sets.OrderBy(s => s.Number))
        {
            foreach (var item in JsonDefaults.ReadList<DocumentSetItem>(set.ItemsJson))
            {
                setOf[item.DocumentId] = set.Number;
            }
        }

        var done = 0;
        foreach (var document in pending)
        {
            if (!contracts.TryGetValue(document.ContractId, out var contract))
            {
                continue;
            }
            try
            {
                var result = await _store.ApplyMetadataAsync(new StoreMetadataRequest(
                    document.StoreKey, document.SiteId, document.DriveId!, document.ItemId!, contract.StoreFolderId, !document.IsCurrent,
                    Fields(document, contract.ContractNo, setOf.TryGetValue(document.Id, out var n) ? n : null)), cancellationToken);
                if (result is not null)
                {
                    if (!string.IsNullOrWhiteSpace(document.RelativePath))
                    {
                        var parts = document.RelativePath!.Split('/');
                        if (parts.Length >= 2)
                        {
                            document.RelativePath = parts[0] + "/" + parts[1] + "/" + (result.SubFolder is null ? "" : result.SubFolder + "/")
                                + (string.IsNullOrEmpty(result.Name) ? parts[^1] : result.Name);
                        }
                    }
                    if (!string.IsNullOrEmpty(result.ETag))
                    {
                        document.ETag = result.ETag;
                    }
                }
                document.StoreMetadataAt = _clock.UtcNow;
                document.StoreMetadataError = null;
                done++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                var message = ex is StorageUnavailableException unavailable ? StorageUnavailableException.UserMessage + " " + unavailable.TechnicalDetail : ex.Message;
                document.StoreMetadataError = message.Length > 1000 ? message.Substring(0, 1000) : message;
            }
        }
        await _db.SaveChangesAsync(cancellationToken);
        return done;
    }
}

/// <summary>
/// December 2026 (after schema step 9): gives rows from before version control their document
/// identity. Each (record, file name) becomes one document; its highest version is current and the
/// rest superseded; the kind of the latest upload applies to all versions; appendices and amendments
/// take the number in their name when it is free ("Appendix 2 – prices.pdf"), else the next one in upload order. Files with different names are never merged. One "Migration"
/// document set per record. Idempotent: only rows without a series are touched.
/// </summary>
public static class DocumentVersionBackfill
{
    public static async Task<int> RunAsync(IAppDbContext db, IClock clock, CancellationToken cancellationToken = default)
    {
        var contractIds = await db.Documents.AsNoTracking().Where(d => d.SeriesId == null)
            .Select(d => d.ContractId).Distinct().Take(2000).ToListAsync(cancellationToken);
        var touched = 0;
        foreach (var contractId in contractIds)
        {
            var documents = await db.Documents.Where(d => d.ContractId == contractId).ToListAsync(cancellationToken);
            var taken = new Dictionary<DocumentKind, HashSet<int>>();
            foreach (var kind in new[] { DocumentKind.Appendix, DocumentKind.Amendment })
            {
                taken[kind] = documents.Where(d => d.SeriesId != null && d.Kind == kind && d.Number.HasValue).Select(d => d.Number!.Value).ToHashSet();
            }
            var groups = documents.Where(d => d.SeriesId == null).GroupBy(d => d.Name)
                .OrderBy(g => g.Min(d => d.UploadedAt)).ToList();
            foreach (var group in groups)
            {
                var versions = group.OrderBy(d => d.Version).ToList();
                var latest = versions[^1];
                var seriesId = Guid.NewGuid();
                int? number = null;
                var title = DocumentVersioning.TitleFromFileName(latest.Name);
                if (DocumentVersioning.IsNumbered(latest.Kind))
                {
                    // The number in the name when it is free ("Appendix 2 – prices.pdf"), else the next one.
                    var (parsed, parsedTitle) = DocumentVersioning.ParseNumberedName(latest.Name);
                    if (parsed is int p && !taken[latest.Kind].Contains(p))
                    {
                        number = p;
                        title = parsedTitle ?? title;
                    }
                    else
                    {
                        number = taken[latest.Kind].Count == 0 ? 1 : taken[latest.Kind].Max() + 1;
                    }
                    taken[latest.Kind].Add(number.Value);
                }
                foreach (var version in versions)
                {
                    version.SeriesId = seriesId;
                    version.Kind = latest.Kind;
                    version.Number = number;
                    version.Title = title;
                    version.IsCurrent = version == latest;
                    version.StoreMetadataAt = null;
                    touched++;
                }
            }
            var setNumbers = await db.DocumentSets.AsNoTracking().Where(s => s.ContractId == contractId).Select(s => s.Number).ToListAsync(cancellationToken);
            db.DocumentSets.Add(new DocumentSet
            {
                Id = Guid.NewGuid(),
                ContractId = contractId,
                Number = setNumbers.Count == 0 ? 1 : setNumbers.Max() + 1,
                CreatedAt = clock.UtcNow,
                Reason = "Migration",
                Note = "Documents from before version control: each file name became one document.",
                ItemsJson = JsonDefaults.Write(DocumentVersioning.Snapshot(documents))
            });
            await db.SaveChangesAsync(cancellationToken);
        }
        return touched;
    }
}
