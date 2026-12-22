using Dafa.Contracts.Core.Common;
using Dafa.Contracts.Core.Domain;
using Dafa.Contracts.Core.Dtos;
using Dafa.Contracts.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Dafa.Contracts.Tests;

/// <summary>December 2026: document identity, versions, document sets, lock rules, back-fill and store metadata.</summary>
public class DocumentVersioningTests
{
    private static Task<DocumentDto> Upload(Actor actor, Guid contractId, string name, DocumentUploadInput input, string text) =>
        actor.Documents.UploadAsync(contractId, name, input, new MemoryStream(ReviewTestHelpers.PdfBytes(text), false));

    [Fact]
    public async Task NewVersion_OfAChosenDocument_UnderAnotherFileName_SupersedesTheOldOne_AndRecordsADocumentSet()
    {
        using var world = new TestWorld();
        var contract = world.AddContract(c => c.Status = ContractStatus.Draft);
        var owner = world.As(world.Owner);

        var sla = await Upload(owner, contract.Id, "SLA.pdf", new DocumentUploadInput { Kind = "Appendix", Title = "SLA" }, "v1");
        Assert.Equal(1, sla.Number);
        Assert.Equal("Appendix 1 \u2013 SLA", sla.Label);
        Assert.True(sla.IsCurrent);

        // A change note is required for a new version.
        await Assert.ThrowsAsync<InputValidationException>(() =>
            Upload(world.As(world.Owner), contract.Id, "SLA v2 final.pdf", new DocumentUploadInput { SeriesId = sla.SeriesId.ToString() }, "v2"));

        var v2 = await Upload(world.As(world.Owner), contract.Id, "SLA v2 final.pdf",
            new DocumentUploadInput { SeriesId = sla.SeriesId.ToString(), ChangeNote = "New response times" }, "v2");
        Assert.Equal(2, v2.Version);
        Assert.Equal(sla.SeriesId, v2.SeriesId);
        Assert.Equal("Appendix", v2.Kind);
        Assert.Equal("Appendix 1 \u2013 SLA", v2.Label);

        using var db = world.NewDb();
        var rows = db.Documents.AsNoTracking().Where(d => d.ContractId == contract.Id).OrderBy(d => d.Version).ToList();
        Assert.False(rows[0].IsCurrent);
        Assert.True(rows[1].IsCurrent);
        Assert.Equal("New response times", rows[1].ChangeNote);

        var sets = await world.As(world.Owner).Documents.GetSetsAsync(contract.Id);
        Assert.Equal(2, sets.Count);
        Assert.Equal("NewVersion", sets[0].Reason);
        Assert.Equal(2, sets[0].Items.Single().Version);
        Assert.Equal("Upload", sets[1].Reason);
    }

    [Fact]
    public async Task Numbers_Names_AndDuplicateFiles_AreChecked()
    {
        using var world = new TestWorld();
        var contract = world.AddContract(c => c.Status = ContractStatus.Draft);

        var first = await Upload(world.As(world.Owner), contract.Id, "Prices.pdf", new DocumentUploadInput { Kind = "Appendix" }, "prices");
        var second = await Upload(world.As(world.Owner), contract.Id, "DPA.pdf", new DocumentUploadInput { Kind = "Appendix", Number = 5 }, "dpa");
        var third = await Upload(world.As(world.Owner), contract.Id, "Spec.pdf", new DocumentUploadInput { Kind = "Appendix" }, "spec");
        Assert.Equal(1, first.Number);
        Assert.Equal(5, second.Number);
        Assert.Equal(6, third.Number);
        Assert.Equal("Prices", first.Title);

        // A number that is taken, the same bytes twice, and a second main document are refused.
        await Assert.ThrowsAsync<InputValidationException>(() =>
            Upload(world.As(world.Owner), contract.Id, "Other.pdf", new DocumentUploadInput { Kind = "Appendix", Number = 5 }, "other"));
        await Assert.ThrowsAsync<InputValidationException>(() =>
            Upload(world.As(world.Owner), contract.Id, "Copy of prices.pdf", new DocumentUploadInput { Kind = "Other" }, "prices"));
        await Upload(world.As(world.Owner), contract.Id, "Agreement.pdf", new DocumentUploadInput { Kind = "Main" }, "main");
        await Assert.ThrowsAsync<InputValidationException>(() =>
            Upload(world.As(world.Owner), contract.Id, "Agreement 2.pdf", new DocumentUploadInput { Kind = "Main" }, "main 2"));

        // A version under a name another document already has is refused.
        await Assert.ThrowsAsync<InputValidationException>(() =>
            Upload(world.As(world.Owner), contract.Id, "DPA.pdf", new DocumentUploadInput { SeriesId = first.SeriesId.ToString(), ChangeNote = "x" }, "new prices"));
    }

    [Fact]
    public async Task ADraft_DoesNotReplaceAFinalVersion_UntilAFinalVersionArrives()
    {
        using var world = new TestWorld();
        var contract = world.AddContract(c => c.Status = ContractStatus.Draft);
        var final = await Upload(world.As(world.Owner), contract.Id, "Agreement.pdf", new DocumentUploadInput { Kind = "Main" }, "final");
        var draft = await Upload(world.As(world.Owner), contract.Id, "Agreement draft 2.pdf",
            new DocumentUploadInput { SeriesId = final.SeriesId.ToString(), Status = "Draft", ChangeNote = "Proposed price change" }, "draft");
        Assert.False(draft.IsCurrent);

        using (var db = world.NewDb())
        {
            Assert.True(db.Documents.AsNoTracking().Single(d => d.Id == final.Id).IsCurrent);
        }

        var signed = await Upload(world.As(world.Owner), contract.Id, "Agreement signed.pdf",
            new DocumentUploadInput { SeriesId = final.SeriesId.ToString(), Status = "Signed", ChangeNote = "Signed copy" }, "signed");
        Assert.True(signed.IsCurrent);
        using (var db = world.NewDb())
        {
            Assert.Single(db.Documents.AsNoTracking().Where(d => d.ContractId == contract.Id && d.IsCurrent));
        }
    }

    [Fact]
    public async Task AfterSubmission_AnyoneWhoCanSeeTheRecord_MayAddAVersion_WithAReason_AndItIsAudited()
    {
        using var world = new TestWorld();
        var draft = world.AddContract(c => c.Status = ContractStatus.Draft);
        var appendix = await Upload(world.As(world.Owner), draft.Id, "SLA.pdf", new DocumentUploadInput { Kind = "Appendix" }, "sla");
        using (var db = world.NewDb())
        {
            db.Contracts.Single(c => c.Id == draft.Id).Status = ContractStatus.Active;
            db.SaveChanges();
        }

        // A reason is required for a new version of an approved document.
        await Assert.ThrowsAsync<InputValidationException>(() =>
            Upload(world.As(world.Owner), draft.Id, "SLA 2.pdf", new DocumentUploadInput { SeriesId = appendix.SeriesId.ToString(), ChangeNote = " " }, "sla 2"));

        var amendment = await Upload(world.As(world.Owner), draft.Id, "Amendment.pdf",
            new DocumentUploadInput { Kind = "Amendment", AmendsSeriesId = appendix.SeriesId.ToString() }, "amendment");
        Assert.Equal(appendix.SeriesId, amendment.AmendsSeriesId);
        var sets = await world.As(world.Owner).Documents.GetSetsAsync(draft.Id);
        Assert.True(sets[0].IsBaseline);
        Assert.Equal("Amendment", sets[0].Reason);

        var replaced = await Upload(world.As(world.Owner), draft.Id, "SLA 2.pdf", new DocumentUploadInput { SeriesId = appendix.SeriesId.ToString(), ChangeNote = "New SLA" }, "sla 2");
        Assert.Equal(2, replaced.Version);
        var audit = Assert.Single(ReviewTestHelpers.Audit(world, draft.Id, "contract.approved-terms-changed"));
        Assert.Contains("New SLA", audit.Text);
    }

    [Fact]
    public async Task ValidAsAt_ReturnsTheVersionThatApplied_OnADate()
    {
        using var world = new TestWorld();
        var contract = world.AddContract(c => c.Status = ContractStatus.Draft);
        var v1 = await Upload(world.As(world.Owner), contract.Id, "Prices 2026.pdf",
            new DocumentUploadInput { Kind = "Appendix", Title = "Prices", ValidFrom = "2026-01-01" }, "2026");
        await Upload(world.As(world.Owner), contract.Id, "Prices 2027.pdf",
            new DocumentUploadInput { SeriesId = v1.SeriesId.ToString(), ValidFrom = "2027-01-01", ChangeNote = "2027 prices" }, "2027");

        var mid2026 = await world.As(world.Owner).Documents.GetValidAsAtAsync(contract.Id, new DateOnly(2026, 6, 30));
        Assert.Equal(1, Assert.Single(mid2026).Version);
        var mid2027 = await world.As(world.Owner).Documents.GetValidAsAtAsync(contract.Id, new DateOnly(2027, 6, 30));
        Assert.Equal(2, Assert.Single(mid2027).Version);
        Assert.Empty(await world.As(world.Owner).Documents.GetValidAsAtAsync(contract.Id, new DateOnly(2025, 6, 30)));
    }

    [Fact]
    public async Task Backfill_GivesOldRowsAnIdentity_ByFileName_WithoutMergingOtherNames()
    {
        using var world = new TestWorld();
        var contract = world.AddContract(c => c.Status = ContractStatus.Draft);
        using (var db = world.NewDb())
        {
            void Add(string name, DocumentKind kind, int version, int day) => db.Documents.Add(new ContractDocument
            {
                Id = Guid.NewGuid(), ContractId = contract.Id, Name = name, Kind = kind, Version = version, StoreKey = name + version,
                UploadedAt = new DateTime(2026, 1, day, 9, 0, 0, DateTimeKind.Utc)
            });
            Add("Agreement.pdf", DocumentKind.Main, 1, 1);
            Add("Agreement.pdf", DocumentKind.Main, 2, 3);
            Add("SLA.pdf", DocumentKind.Appendix, 1, 2);
            Add("SLA final.pdf", DocumentKind.Appendix, 1, 4);
            db.SaveChanges();
        }

        using (var db = world.NewDb())
        {
            Assert.Equal(4, await DocumentVersionBackfill.RunAsync(db, world.Clock));
            Assert.Equal(0, await DocumentVersionBackfill.RunAsync(db, world.Clock));
        }

        using (var db = world.NewDb())
        {
            var rows = db.Documents.AsNoTracking().Where(d => d.ContractId == contract.Id).ToList();
            Assert.Equal(3, rows.Select(d => d.SeriesId).Distinct().Count());
            var agreement = rows.Where(d => d.Name == "Agreement.pdf").OrderBy(d => d.Version).ToList();
            Assert.Equal(agreement[0].SeriesId, agreement[1].SeriesId);
            Assert.False(agreement[0].IsCurrent);
            Assert.True(agreement[1].IsCurrent);
            Assert.Equal(1, rows.Single(d => d.Name == "SLA.pdf").Number);
            Assert.Equal(2, rows.Single(d => d.Name == "SLA final.pdf").Number);
            var set = db.DocumentSets.AsNoTracking().Single(s => s.ContractId == contract.Id);
            Assert.Equal("Migration", set.Reason);
            Assert.Equal(3, JsonDefaults.ReadList<DocumentSetItem>(set.ItemsJson).Count);
        }
    }

    [Fact]
    public async Task MetadataSync_WritesTheColumns_AndMovesSupersededFiles()
    {
        using var world = new TestWorld();
        world.Store.SupportsMetadata = true;
        var contract = world.AddContract(c => { c.Status = ContractStatus.Draft; c.StoreFolderId = "folder-1"; });
        var v1 = await Upload(world.As(world.Owner), contract.Id, "SLA.pdf", new DocumentUploadInput { Kind = "Appendix", Title = "SLA" }, "v1");
        await Upload(world.As(world.Owner), contract.Id, "SLA 2.pdf", new DocumentUploadInput { SeriesId = v1.SeriesId.ToString(), ChangeNote = "x" }, "v2");
        using (var db = world.NewDb())
        {
            // The memory store has no item ids; give the rows SharePoint-like locations.
            foreach (var row in db.Documents.Where(d => d.ContractId == contract.Id))
            {
                row.DriveId = "drive-1";
                row.ItemId = "item-" + row.Version;
                row.RelativePath = "Purchasing/" + contract.ContractNo + "/file v" + row.Version + ".pdf";
            }
            db.SaveChanges();
        }

        Assert.Equal(2, await world.As(world.Owner).Metadata.SyncContractAsync(contract.Id));
        var old = world.Store.MetadataRequests.Single(r => r.ItemId == "item-1");
        Assert.True(old.Superseded);
        Assert.Equal("Superseded", old.Fields["DafaStatus"]);
        Assert.Equal(false, old.Fields["DafaIsCurrent"]);
        var current = world.Store.MetadataRequests.Single(r => r.ItemId == "item-2");
        Assert.False(current.Superseded);
        Assert.Equal(2, current.Fields["DafaVersion"]);
        Assert.Equal(1, current.Fields["DafaDocumentNo"]);
        Assert.Equal(2, current.Fields["DafaDocumentSet"]);

        using (var db = world.NewDb())
        {
            var moved = db.Documents.AsNoTracking().Single(d => d.ItemId == "item-1");
            Assert.Equal("Purchasing/" + contract.ContractNo + "/Superseded/stored-item-1.pdf", moved.RelativePath);
            Assert.NotNull(moved.StoreMetadataAt);
        }
        // Nothing left to do.
        Assert.Equal(0, await world.As(world.Owner).Metadata.SyncPendingAsync());
    }

    [Fact]
    public void StoredNames_FollowTheNamingStandard_AndNumbersAreReadFromNames()
    {
        Assert.Equal((2, "price list 2026"), DocumentVersioning.ParseNumberedName("Appendix 2 \u2013 price list 2026.pdf"));
        Assert.Equal((3, (string?)null), DocumentVersioning.ParseNumberedName("Bilag 3.pdf"));
        Assert.Equal(((int?)null, (string?)null), DocumentVersioning.ParseNumberedName("SLA.pdf"));
        Assert.Equal("C-2026-0012 \u2013 Appendix 03 \u2013 SLA.pdf", DocumentVersioning.StoredBaseName("C-2026-0012", DocumentKind.Appendix, 3, "SLA", "whatever.pdf"));
        Assert.Equal("C-2026-0012 \u2013 Main document \u2013 Supply agreement.docx", DocumentVersioning.StoredBaseName("C-2026-0012", DocumentKind.Main, null, "Supply agreement", "a.docx"));
        Assert.Equal("C-2026-0012 \u2013 Approval log.txt", DocumentVersioning.StoredBaseName("C-2026-0012", DocumentKind.ApprovalLog, null, "Approval log C-2026-0012", "a.txt"));
    }
}
