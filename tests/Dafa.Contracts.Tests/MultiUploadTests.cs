using Dafa.Contracts.Core.Common;
using Dafa.Contracts.Core.Domain;
using Dafa.Contracts.Core.Dtos;
using Dafa.Contracts.Core.Services;
using Dafa.Contracts.Infrastructure.Providers;
using Microsoft.EntityFrameworkCore;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace Dafa.Contracts.Tests;

/// <summary>December 2026: multi-document upload with suggested roles, free OCR of scans, upload batches.</summary>
public class MultiUploadTests
{
    /// <summary>A real PDF with one page of text.</summary>
    public static byte[] TextPdf(params string[] lines)
    {
        var builder = new PdfDocumentBuilder();
        var page = builder.AddPage(PageSize.A4);
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        var y = 780d;
        foreach (var line in lines)
        {
            page.AddText(line, 11, new UglyToad.PdfPig.Core.PdfPoint(50, y), font);
            y -= 16;
        }
        return builder.Build();
    }

    private static readonly string[] MainContract =
    {
        "MASTER SUPPLY AGREEMENT",
        "This agreement is made between DAFA A/S, a company registered in Denmark, and Nordisk Plast ApS, a company",
        "registered in Denmark. The agreement enters into force on 1 March 2024 and is governed by Danish law.",
        "Either party may terminate the agreement with three months notice."
    };

    private static readonly string[] Appendix =
    {
        "Appendix 2 to the Master Supply Agreement dated 1 March 2024",
        "Service levels between DAFA A/S and Nordisk Plast ApS. Delivery within 5 working days."
    };

    private static ContractInput Input(TestWorld world, string title) => new()
    {
        Title = title,
        TypeId = world.TypeSupplier,
        SupplierId = world.DefaultSupplier,
        CounterpartyName = "Nordisk Plast ApS",
        EntityId = world.EntityA,
        DepartmentId = world.Purchasing,
        OwnerId = world.Owner,
        ReminderRecipient = ReminderRecipient.Owner,
        StartDate = new DateOnly(2024, 3, 1),
        EndDate = new DateOnly(2027, 2, 28),
        NoticePeriodDays = 90,
        AutoRenew = false,
        Currency = "DKK",
        AnnualValue = 100_000m,
        ChangeOfControl = false
    };

    // ---------- fixed-choice fields ----------

    [Fact]
    public async Task PaymentTerms_MustComeFromTheList_ButAStoredTermStaysValid()
    {
        using var world = new TestWorld();
        var admin = world.As(world.Admin);
        var net30 = await admin.PaymentTerms.CreateAsync(new PaymentTermInput { Code = "N30", Name = "Net 30 days", Days = 30 });
        var owner = world.As(world.Owner);

        // A suggestion from an upload that is not in the list cannot be saved.
        var input = Input(world, "Supply agreement");
        input.PaymentTerms = "Current month + 30 days";
        var error = await Assert.ThrowsAsync<InputValidationException>(() => owner.Commands.CreateAsync(input));
        Assert.True(error.Errors.ContainsKey("paymentTerms"));

        input.PaymentTerms = "net 30 DAYS";
        var id = await owner.Commands.CreateAsync(input);

        // The admin renames the term: the contract keeps its text and still saves unchanged...
        await admin.PaymentTerms.UpdateAsync(net30.Id, new PaymentTermInput { Code = "N30", Name = "30 days net", Days = 30 });
        input.Title = "Supply agreement 2025";
        await owner.Commands.UpdateAsync(id, input);
        // ...but a new value must come from the list.
        input.PaymentTerms = "Net 45 days";
        error = await Assert.ThrowsAsync<InputValidationException>(() => owner.Commands.UpdateAsync(id, input));
        Assert.True(error.Errors.ContainsKey("paymentTerms"));
    }

    // ---------- suggested role ----------

    [Theory]
    [InlineData("Bilag 2 til Rammeaftale om levering af emballage mellem DAFA A/S og Nordisk Plast ApS", "x.pdf", "Appendix", "2", "Rammeaftale om levering af emballage")]
    [InlineData("Appendix B to the Master Supply Agreement dated 1 March 2024", "x.pdf", "Appendix", "B", "Master Supply Agreement")]
    [InlineData("Tillæg 1 til Lejekontrakt, Industrivej 4. Lejen reguleres fra 1. januar 2025.", "x.pdf", "Amendment", "1", "Lejekontrakt")]
    [InlineData("AMENDMENT NO. 3 to the Distribution Agreement between DAFA A/S and Acme Ltd", "x.pdf", "Amendment", "3", "Distribution Agreement")]
    [InlineData("MASTER SUPPLY AGREEMENT between DAFA A/S and Nordisk Plast ApS. The supplier shall deliver, see Appendix 2.", "x.pdf", "Main", null, null)]
    [InlineData("", "Bilag 4 - Prisliste.pdf", "Appendix", "4", null)]
    [InlineData("", "Allonge 2 Nordisk Plast.pdf", "Amendment", "2", null)]
    public void Role_IsSuggested_FromTheStartOfTheTextOrTheFileName(string text, string fileName, string kind, string? number, string? parent)
    {
        var role = DocumentRoleDetector.Detect(text, fileName);
        Assert.Equal(kind, role.Kind);
        Assert.Equal(number, role.Number);
        if (parent is not null)
        {
            Assert.Equal(parent, role.ParentTitle);
        }
        Assert.InRange(role.Confidence, 0.3, 1);
        Assert.False(string.IsNullOrWhiteSpace(role.Reason));
    }

    [Fact]
    public void Role_OfAFileWithNothingToGoOn_IsMainWithLowConfidence()
    {
        var role = DocumentRoleDetector.Detect("", "scan0001.pdf");
        Assert.Equal("Main", role.Kind);
        Assert.True(role.Confidence < 0.5);
    }

    [Fact]
    public void DanishCounterparty_IsFound_InMellemOg()
    {
        var analysis = HeuristicExtraction.Analyze(
            "Rammeaftale om levering mellem DAFA A/S (CVR 12345678) og Nordisk Plast ApS (CVR 87654321). Aftalen gælder fra 1. marts 2024.",
            "aftale.pdf", 1);
        Assert.Contains(analysis.Suggestions, s => s.Field == "counterpartyName" && s.Value == "Nordisk Plast ApS");
    }

    [Fact]
    public void LabelledPartyLines_GiveTheCounterparty_AndTheBannerIsNotTheTitle()
    {
        var analysis = HeuristicExtraction.Analyze(string.Join("\n",
            "FICTIONAL TEST DOCUMENT - NOT A REAL CONTRACT",
            "IT Service and Support Agreement",
            "Parties",
            "Supplier: Nordlys Data ApS, Havnegade 14, 8000 Aarhus C, Denmark, CVR 99887766 (\"Supplier\")",
            "Customer: DAFA [test entity], Denmark (\"Customer\")",
            "Agreement no.: NLD-2026-0417",
            "1. Scope. The Supplier shall provide managed IT support."), "Test contract 1.pdf", 1);

        Assert.Contains(analysis.Suggestions, s => s.Field == "counterpartyName" && s.Value == "Nordlys Data ApS");
        Assert.Contains(analysis.Suggestions, s => s.Field == "title" && s.Value == "IT Service and Support Agreement");
    }

    [Fact]
    public void DanishPartyLines_SkipDafa_AndDanishTitleIsRead()
    {
        var analysis = HeuristicExtraction.Analyze(string.Join("\n",
            "FIKTIVT TESTDOKUMENT - IKKE EN RIGTIG KONTRAKT",
            "Leverance- og samarbejdsaftale",
            "Parter",
            "Leverandør: DAFA [testenhed], Danmark (\"DAFA\")",
            "Kunde: Vestkyst Byg & Anlæg A/S, Industrivej 7, 6700 Esbjerg, CVR 11223344 (\"Kunden\")",
            "1. Aftalens genstand. DAFA leverer tætningslister til Kundens byggeprojekter."), "scan.pdf", 2);

        Assert.Contains(analysis.Suggestions, s => s.Field == "counterpartyName" && s.Value == "Vestkyst Byg & Anlæg A/S");
        Assert.Contains(analysis.Suggestions, s => s.Field == "title" && s.Value == "Leverance- og samarbejdsaftale");
    }

    [Fact]
    public async Task OwnLegalEntity_IsNeverTheSuggestedCounterparty()
    {
        using var world = new TestWorld();
        var owner = world.As(world.Owner);
        var batch = await owner.Batches.CreateAsync();

        var file = await owner.Batches.AddFileAsync(batch.Id, "lease.pdf", TextPdf(
            "Office Lease",
            "Landlord: Entity A, Copenhagen",
            "Tenant: Nordisk Plast ApS, Aarhus",
            "The lease starts on 1 March 2024."));

        Assert.Contains(file.Suggestions, s => s.Field == "counterpartyName" && s.Value == "Nordisk Plast ApS");
    }

    // ---------- OCR ----------

    [Fact]
    public async Task ScannedPdf_IsReadWithOcr_AndGetsARole()
    {
        Assert.True(OcrReader.Available, "OCR language data should be copied next to the tests: " + OcrReader.TessdataPath);
        var bytes = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "scanned-appendix.pdf"));

        var analysis = await new HeuristicContractAnalyzer().AnalyzeAsync("scan0001.pdf", bytes);

        Assert.True(analysis.Ocr, "OCR did not run: " + (OcrReader.LastError ?? "no engine error"));
        Assert.Equal(OcrReader.ScanNote, analysis.Note);
        Assert.Contains("Nordisk Plast", analysis.Text);
        Assert.NotNull(analysis.Role);
        Assert.Equal("Appendix", analysis.Role!.Kind);
        Assert.Equal("2", analysis.Role.Number);
        Assert.Contains(analysis.Suggestions, s => s.Field == "counterpartyName" && s.Value.Contains("Nordisk Plast"));
    }

    [Fact]
    public async Task ScannedPdf_WithOcrSwitchedOff_SaysThereIsNoText()
    {
        var bytes = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "scanned-appendix.pdf"));
        lock (OcrTestGate.Gate)
        {
            OcrReader.Configure(false, null, null);
            try
            {
                var extracted = TextExtractor.Extract("scan.pdf", bytes);
                Assert.Equal("", extracted.Text);
                Assert.Equal(OcrReader.NoOcrNote, extracted.Note);
                Assert.False(extracted.Ocr);
            }
            finally
            {
                OcrReader.Configure(true, null, null);
            }
        }
    }

    [Fact]
    public void TextPdf_IsNotSentToOcr()
    {
        var extracted = TextExtractor.Extract("contract.pdf", TextPdf(MainContract));
        Assert.False(extracted.Ocr);
        Assert.Contains("MASTER SUPPLY AGREEMENT", extracted.Text);
        Assert.Null(extracted.Note);
    }

    // ---------- upload batches ----------

    [Fact]
    public async Task Batch_HoldsFilesWithRoles_AndOneCreateStoresMainAndAppendixTogether()
    {
        using var world = new TestWorld();
        var owner = world.As(world.Owner);

        var batch = await owner.Batches.CreateAsync();
        var main = await owner.Batches.AddFileAsync(batch.Id, "Master supply agreement.pdf", TextPdf(MainContract));
        var appendix = await owner.Batches.AddFileAsync(batch.Id, "SLA.pdf", TextPdf(Appendix));
        Assert.Equal("Main", main.Role?.Kind);
        Assert.Equal("Appendix", appendix.Role?.Kind);
        Assert.Equal("2", appendix.Role?.Number);

        // The browser's state is kept as it is, and the batch reads back with both files and their analysis.
        using (var state = System.Text.Json.JsonDocument.Parse("{\"step\":\"sort\",\"groups\":[{\"id\":\"g1\",\"files\":[\"a\",\"b\"]}]}"))
        {
            await owner.Batches.SaveStateAsync(batch.Id, new UploadBatchStateInput { State = state.RootElement.Clone() });
        }
        var read = await owner.Batches.GetAsync(batch.Id);
        Assert.Equal(2, read.Files.Count);
        Assert.Equal("sort", read.State.GetProperty("step").GetString());
        Assert.Equal("Appendix", read.Files.Single(f => f.UploadId == appendix.UploadId).Role?.Kind);
        Assert.Equal(world.Clock.UtcNow.AddDays(UploadBatchService.KeepDays), read.ExpiresAt);

        var input = Input(world, "Master supply agreement");
        input.UploadId = main.UploadId;
        input.AttachedUploads = new List<AttachedUploadInput> { new() { UploadId = appendix.UploadId, Kind = "Appendix", Number = "2" } };
        var contractId = await owner.Commands.CreateAsync(input);

        var documents = await owner.Db.Documents.AsNoTracking().Where(d => d.ContractId == contractId).OrderBy(d => d.Name).ToListAsync();
        Assert.Equal(2, documents.Count);
        Assert.Equal(DocumentKind.Main, documents.Single(d => d.Name == "Master supply agreement.pdf").Kind);
        Assert.Equal(DocumentKind.Appendix, documents.Single(d => d.Name == "SLA.pdf").Kind);
        // The confirmed number becomes the appendix's identity (document version control).
        Assert.Equal(2, documents.Single(d => d.Name == "SLA.pdf").Number);
        // The text read at upload is the search text: no second read by the backfill job.
        var texts = await owner.Db.DocumentTexts.AsNoTracking().Where(t => t.ContractId == contractId).ToListAsync();
        Assert.Equal(2, texts.Count);
        Assert.Contains(texts, t => t.Text.Contains("Service levels"));
        Assert.Empty(await owner.Db.PendingUploads.AsNoTracking().Where(u => u.BatchId == batch.Id).ToListAsync());

        // All files used: the browser closes the batch.
        await owner.Batches.DeleteAsync(batch.Id);
        Assert.Empty(await owner.Batches.ListMineAsync());
    }

    [Fact]
    public async Task Batch_IsPrivate_ToItsCreator()
    {
        using var world = new TestWorld();
        var batch = await world.As(world.Owner).Batches.CreateAsync();
        var file = await world.As(world.Owner).Batches.AddFileAsync(batch.Id, "a.pdf", TextPdf(MainContract));

        var admin = world.As(world.Admin);
        await Assert.ThrowsAsync<NotFoundException>(() => admin.Batches.GetAsync(batch.Id));
        await Assert.ThrowsAsync<NotFoundException>(() => admin.Batches.AddFileAsync(batch.Id, "b.pdf", TextPdf(Appendix)));
        await Assert.ThrowsAsync<NotFoundException>(() => admin.Batches.DeleteAsync(batch.Id));
        Assert.Empty(await admin.Batches.ListMineAsync());

        // Nor can another user attach its files to a record.
        var input = Input(world, "Taken");
        input.OwnerId = world.Admin;
        input.AttachedUploads = new List<AttachedUploadInput> { new() { UploadId = file.UploadId, Kind = "Appendix" } };
        var error = await Assert.ThrowsAsync<InputValidationException>(() => admin.Commands.CreateAsync(input));
        Assert.True(error.Errors.ContainsKey("attachedUploads"));
    }

    [Fact]
    public async Task Batch_RefusesReaders_AndMoreThanTheMaximumOfFiles()
    {
        using var world = new TestWorld();
        await Assert.ThrowsAsync<ForbiddenException>(() => world.As(world.Legal).Batches.CreateAsync());

        var owner = world.As(world.Owner);
        var batch = await owner.Batches.CreateAsync();
        for (var i = 0; i < UploadBatchService.MaxFiles; i++)
        {
            await owner.Batches.AddFileAsync(batch.Id, "file " + i + ".pdf", TextPdf("Agreement number " + i));
        }
        var error = await Assert.ThrowsAsync<InputValidationException>(() => owner.Batches.AddFileAsync(batch.Id, "one more.pdf", TextPdf("x")));
        Assert.Contains(UploadBatchService.MaxFiles.ToString(), string.Join(" ", error.Errors["file"]));
    }

    [Fact]
    public async Task UploadOfAFileAlreadyStored_IsFlaggedAsDuplicate()
    {
        using var world = new TestWorld();
        var owner = world.As(world.Owner);
        var bytes = TextPdf(MainContract);
        var first = await owner.Intake.ExtractAsync("Master.pdf", bytes);
        var input = Input(world, "Master");
        input.UploadId = first.UploadId;
        var contractId = await owner.Commands.CreateAsync(input);

        var batch = await owner.Batches.CreateAsync();
        var again = await owner.Batches.AddFileAsync(batch.Id, "Copy of master.pdf", bytes);
        Assert.NotNull(again.Duplicate);
        Assert.Equal(contractId, again.Duplicate!.ContractId);
        Assert.Equal("Master.pdf", again.Duplicate.DocumentName);
    }

    [Fact]
    public async Task Purge_RemovesBatchesUntouchedFor14Days_WithTheirFiles_AndKeepsNewerOnes()
    {
        using var world = new TestWorld();
        var owner = world.As(world.Owner);
        var old = await owner.Batches.CreateAsync();
        await owner.Batches.AddFileAsync(old.Id, "old.pdf", TextPdf(MainContract));
        world.Clock.AdvanceDays(10);
        var recent = await owner.Batches.CreateAsync();
        await owner.Batches.AddFileAsync(recent.Id, "recent.pdf", TextPdf(MainContract));
        world.Clock.AdvanceDays(5);

        await owner.Jobs.PurgePendingUploadsAsync();

        var left = await owner.Batches.ListMineAsync();
        Assert.Equal(new[] { recent.Id }, left.Select(b => b.Id).ToArray());
        // Files of an open batch outlive the 7 days of a single upload.
        world.Clock.AdvanceDays(3);
        await owner.Jobs.PurgePendingUploadsAsync();
        Assert.Single((await owner.Batches.GetAsync(recent.Id)).Files);
        Assert.Equal(1, await owner.Db.PendingUploads.CountAsync());
    }

    [Fact]
    public async Task SingleUpload_StillWorks_AndKeepsItsText()
    {
        using var world = new TestWorld();
        var owner = world.As(world.Owner);
        var result = await owner.Intake.ExtractAsync("Master.pdf", TextPdf(MainContract));
        Assert.Equal("Main", result.Role?.Kind);
        var input = Input(world, "Master");
        input.UploadId = result.UploadId;
        var contractId = await owner.Commands.CreateAsync(input);
        Assert.Single(await owner.Db.DocumentTexts.AsNoTracking().Where(t => t.ContractId == contractId).ToListAsync());
    }
}

/// <summary>Tests that switch OCR off take this lock, so they never overlap.</summary>
internal static class OcrTestGate
{
    public static readonly object Gate = new();
}
