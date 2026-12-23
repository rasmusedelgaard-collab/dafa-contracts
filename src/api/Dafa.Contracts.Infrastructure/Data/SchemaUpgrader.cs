using System.Data.Common;
using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Dafa.Contracts.Infrastructure.Data;

public sealed class SchemaUpgradeResult
{
    /// <summary>Versions applied in this run (empty when the database was already current).</summary>
    public List<int> AppliedVersions { get; } = new();
    /// <summary>DDL statements that were executed, in order.</summary>
    public List<string> Statements { get; } = new();
    /// <summary>Index statements that failed (logged, not fatal), e.g. because existing rows break a unique index.</summary>
    public List<string> Warnings { get; } = new();
    public int CurrentVersion { get; set; }
}

/// <summary>
/// Idempotent, versioned startup schema upgrade for SQL Server and Sqlite (no EF migrations yet).
///
/// How it works:
/// - <c>EnsureCreated</c> still creates a brand-new database from the model. On a database that
///   already has tables it does nothing, so new tables and columns are added here.
/// - A <c>SchemaVersion</c> table (outside the EF model) records which numbered steps have run.
/// - Each step only ADDS: it creates missing tables, adds missing columns (NOT NULL columns get a
///   default so existing rows stay valid) and creates missing indexes. Every statement is guarded by
///   an existence check, so a step can run any number of times; nothing is ever dropped or rewritten.
/// - Column types, nullability, keys and indexes are read from the EF Core relational model for the
///   current provider, so the DDL is exactly what EnsureCreated would have produced.
/// - Step 1 = phase 2 baseline, step 2 = release 3, step 3 = release 4, step 4 = SharePoint hardening,
///   step 5 = release 5 (outbox HTML and status, holiday cover bookkeeping), step 6 = custom field
///   department scope and payment terms, step 7 = customer contracts (side, ERP customer number), step 8 = approver roles,
///   step 9 = document identity and version control.
///   step 10 = task and obligation completion history.
///   step 11 = multi-document upload (upload batches).
///   step 12 = DAFA standard rules.
///   step 13 = source of a task or obligation (follow-ups from Data control).
/// - A failed table or column statement stops startup (better than running on a half schema); a
///   failed index (for example duplicates already in the data) is logged as a warning and tried
///   again on the next start.
/// </summary>
public sealed class SchemaUpgrader
{
    private readonly AppDbContext _db;
    private readonly ILogger _logger;

    public SchemaUpgrader(AppDbContext db, ILogger? logger = null)
    {
        _db = db;
        _logger = logger ?? NullLogger.Instance;
    }

    public sealed record ColumnRef(string Table, string Column);

    public sealed class Step
    {
        public Step(int version, string description, string[] tables, ColumnRef[] columns, string[] indexTables)
        {
            Version = version;
            Description = description;
            Tables = tables;
            Columns = columns;
            IndexTables = indexTables;
        }

        public int Version { get; }
        public string Description { get; }
        /// <summary>Tables to create when missing.</summary>
        public string[] Tables { get; }
        /// <summary>Columns to add when missing (the table must exist).</summary>
        public ColumnRef[] Columns { get; }
        /// <summary>Tables whose model indexes are created when missing.</summary>
        public string[] IndexTables { get; }
    }

    /// <summary>The ordered steps. Append new steps at the end; never change a released one.</summary>
    public static readonly IReadOnlyList<Step> Steps = new List<Step>
    {
        new Step(1,
            "Baseline of phase 2: concurrency tokens, renewal term, reminder term key and attempts, unique indexes",
            Array.Empty<string>(),
            new[]
            {
                new ColumnRef("Contracts", "Version"),
                new ColumnRef("Contracts", "LastRenewedDeadline"),
                new ColumnRef("ApprovalInstances", "Version"),
                new ColumnRef("ApprovalSteps", "Version"),
                new ColumnRef("Reminders", "TermKey"),
                new ColumnRef("Reminders", "Attempts")
            },
            new[] { "Users", "Documents", "Reminders", "ApprovalInstances" }),
        new Step(2,
            "Release 3: search text, custom fields, field rules, currencies, tags, imports, sync sources, notification and job settings, saved views, watchers, comments, in-app notifications, preferences",
            new[]
            {
                "DocumentTexts", "CustomFieldDefinitions", "CustomFieldValues", "ContractTypeFieldRules", "Currencies",
                "Tags", "ContractTags", "ImportFiles", "ImportRuns", "SyncSources", "NotificationSettings",
                "ReminderSchedules", "JobSchedules", "AppSettings", "SavedViews", "ContractWatchers", "ContractComments",
                "InAppNotifications", "UserPreferences", "DataRoomExports"
            },
            new[]
            {
                new ColumnRef("LegalEntities", "Country"),
                new ColumnRef("LegalEntities", "Currency"),
                new ColumnRef("LegalEntities", "IsActive"),
                new ColumnRef("Suppliers", "MergedIntoId"),
                new ColumnRef("Suppliers", "Kind"),
                new ColumnRef("Suppliers", "City"),
                new ColumnRef("Suppliers", "Email"),
                new ColumnRef("Suppliers", "Phone"),
                new ColumnRef("Suppliers", "Source"),
                new ColumnRef("Suppliers", "UpdatedAt"),
                new ColumnRef("Users", "Source"),
                new ColumnRef("Users", "LastSignInAt"),
                new ColumnRef("Contracts", "ExternalRef"),
                new ColumnRef("AuditEvents", "DataJson"),
                new ColumnRef("OutboxMessages", "Channel")
            },
            new[]
            {
                "Contracts", "AuditEvents", "DocumentTexts", "CustomFieldDefinitions", "CustomFieldValues",
                "ContractTypeFieldRules", "ContractTags", "ImportRuns", "NotificationSettings", "ReminderSchedules",
                "SavedViews", "ContractWatchers", "ContractComments", "InAppNotifications", "DataRoomExports"
            }),
        new Step(3,
            "Release 4: template categories, branding, e-signature requests and signatories, SharePoint and Entra mapping on legal entities and departments, signing permission and home entity on users, category, types and language on templates, theme preference",
            new[] { "TemplateCategories", "BrandingAssets", "SignatureRequests", "Signatories" },
            new[]
            {
                new ColumnRef("LegalEntities", "SharePointSiteUrl"),
                new ColumnRef("LegalEntities", "SharePointSiteId"),
                new ColumnRef("LegalEntities", "ManagementGroupId"),
                new ColumnRef("LegalEntities", "ManagementGroupName"),
                new ColumnRef("LegalEntities", "LinkStatus"),
                new ColumnRef("LegalEntities", "LinkCheckedAt"),
                new ColumnRef("LegalEntities", "LinkMessage"),
                new ColumnRef("Departments", "LibraryName"),
                new ColumnRef("Departments", "GroupId"),
                new ColumnRef("Departments", "GroupName"),
                new ColumnRef("Departments", "LinkStatus"),
                new ColumnRef("Departments", "LinkCheckedAt"),
                new ColumnRef("Departments", "LinkMessage"),
                // NOT NULL: existing users get 0 (nobody may send for signature until an administrator says so).
                new ColumnRef("Users", "CanSendForSignature"),
                new ColumnRef("Users", "SignatureEntityIdsJson"),
                new ColumnRef("Users", "HomeEntityId"),
                new ColumnRef("Templates", "CategoryId"),
                new ColumnRef("Templates", "ContractTypeIdsJson"),
                new ColumnRef("Templates", "Language"),
                // NOT NULL: existing preference rows get 'light'.
                new ColumnRef("UserPreferences", "Theme")
            },
            new[] { "Templates", "SignatureRequests", "Signatories" }),
        new Step(4,
            "SharePoint hardening: store address and content hash on documents, the contract folder on contracts, deferred approval log, retry bookkeeping for search text, reconciliation reports",
            new[] { "StorageReconciliationReports" },
            new[]
            {
                new ColumnRef("Documents", "SiteId"),
                new ColumnRef("Documents", "DriveId"),
                new ColumnRef("Documents", "ItemId"),
                new ColumnRef("Documents", "RelativePath"),
                new ColumnRef("Documents", "ETag"),
                new ColumnRef("Documents", "CTag"),
                new ColumnRef("Documents", "ContentHash"),
                new ColumnRef("Contracts", "StoreDriveId"),
                new ColumnRef("Contracts", "StoreFolderId"),
                new ColumnRef("Contracts", "StoreFolderUrl"),
                // NOT NULL, default 0: no approval log is pending on existing approvals.
                new ColumnRef("ApprovalInstances", "LogPending"),
                // NOT NULL, default 0: existing text rows have had no retries.
                new ColumnRef("DocumentTexts", "Attempts"),
                new ColumnRef("DocumentTexts", "NextAttemptAt")
            },
            new[] { "StorageReconciliationReports" }),
        new Step(5,
            "Release 5: HTML and text part, event, status, error, attempts and resend link on outbox messages; area and subject on audit events; who registered a holiday cover, when, and a note",
            Array.Empty<string>(),
            new[]
            {
                new ColumnRef("OutboxMessages", "Html"),
                new ColumnRef("OutboxMessages", "TextBody"),
                new ColumnRef("OutboxMessages", "Event"),
                // NOT NULL: existing rows get 'Stored' (recorded; whether they were delivered is in DeliveredAt).
                new ColumnRef("OutboxMessages", "Status"),
                new ColumnRef("OutboxMessages", "Error"),
                // NOT NULL, default 0.
                new ColumnRef("OutboxMessages", "Attempts"),
                new ColumnRef("OutboxMessages", "ResentFromId"),
                new ColumnRef("AuditEvents", "Area"),
                new ColumnRef("AuditEvents", "Subject"),
                new ColumnRef("HolidayCovers", "CreatedById"),
                new ColumnRef("HolidayCovers", "CreatedAt"),
                new ColumnRef("HolidayCovers", "UpdatedAt"),
                new ColumnRef("HolidayCovers", "Note")
            },
            new[] { "OutboxMessages", "HolidayCovers", "AuditEvents" }),
        new Step(6,
            "December 2026: department scope on custom fields; payment terms master data",
            new[] { "PaymentTerms" },
            new[]
            {
                new ColumnRef("CustomFieldDefinitions", "DepartmentIdsJson")
            },
            new[] { "PaymentTerms" }),
        new Step(7,
            "December 2026: customer contracts: side (buy, sell, neutral) on contract types and approval rules; ERP customer number on counterparties",
            Array.Empty<string>(),
            new[]
            {
                // NOT NULL, default 0 = Buy: every existing type was supplier side or neutral; the
                // initializer sets the seeded neutral types to Neutral once, right after this step.
                new ColumnRef("ContractTypes", "Side"),
                new ColumnRef("ApprovalRules", "Side"),
                new ColumnRef("Suppliers", "ErpCustomerNo")
            },
            new[] { "Suppliers" }),
        new Step(8,
            "December 2026: approver roles maintained in Settings, their holders (manual or synced from Entra groups) and fallback roles",
            new[] { "ApproverRoles", "ApproverRoleHolders", "ApproverRoleGroups" },
            Array.Empty<ColumnRef>(),
            new[] { "ApproverRoles", "ApproverRoleHolders", "ApproverRoleGroups" }),
        new Step(9,
            "December 2026: document identity and version control (series, number, title, status, current, valid from, change note), document sets, SharePoint metadata state",
            new[] { "DocumentSets" },
            new[]
            {
                new ColumnRef("Documents", "SeriesId"),
                new ColumnRef("Documents", "Number"),
                new ColumnRef("Documents", "Title"),
                // NOT NULL, default 1 = Final: every existing upload was a finished file.
                new ColumnRef("Documents", "Status"),
                // NOT NULL, default 0; the start-up backfill marks the latest version of each name current.
                new ColumnRef("Documents", "IsCurrent"),
                new ColumnRef("Documents", "ValidFrom"),
                new ColumnRef("Documents", "ChangeNote"),
                new ColumnRef("Documents", "AmendsSeriesId"),
                new ColumnRef("Documents", "StoreMetadataAt"),
                new ColumnRef("Documents", "StoreMetadataError")
            },
            new[] { "Documents", "DocumentSets" }),
        new Step(10,
            "December 2026: completion history for tasks and obligations (who marked each period done, when, and an optional note)",
            new[] { "ObligationCompletions" },
            Array.Empty<ColumnRef>(),
            new[] { "ObligationCompletions" }),
        new Step(11,
            "December 2026: multi-document upload: upload batches; batch, analysis, extracted text and hash on pending uploads",
            new[] { "UploadBatches" },
            new[]
            {
                new ColumnRef("PendingUploads", "BatchId"),
                new ColumnRef("PendingUploads", "AnalysisJson"),
                new ColumnRef("PendingUploads", "ExtractedText"),
                new ColumnRef("PendingUploads", "ContentHash")
            },
            new[] { "UploadBatches", "PendingUploads" }),
        new Step(12,
            "December 2026: DAFA standard rules; liability cap in months and reasons for deviations on contracts",
            new[] { "StandardRules" },
            new[]
            {
                new ColumnRef("Contracts", "LiabilityCapMonths"),
                new ColumnRef("Contracts", "DeviationReasonsJson")
            },
            new[] { "StandardRules" }),
        new Step(13,
            "December 2026: where a task or obligation came from (follow-ups asked for in Data control)",
            Array.Empty<string>(),
            new[] { new ColumnRef("Obligations", "Source") },
            Array.Empty<string>())
    };

    /// <summary>Defaults for NOT NULL columns added to tables that already have rows, where 0/''/empty is wrong.</summary>
    private static readonly Dictionary<string, string> DefaultOverrides = new(StringComparer.OrdinalIgnoreCase)
    {
        ["LegalEntities.IsActive"] = "1",
        // Release 4. Stated explicitly although 0 is also the generic default: the permission must be off.
        ["Users.CanSendForSignature"] = "0",
        ["UserPreferences.Theme"] = "'light'",
        // Release 5.
        ["OutboxMessages.Status"] = "'Stored'",
        ["OutboxMessages.Attempts"] = "0",
        // December 2026 (step 9): existing documents are finished files.
        ["Documents.Status"] = "1"
    };

    private bool IsSqlServer => (_db.Database.ProviderName ?? "").IndexOf("SqlServer", StringComparison.OrdinalIgnoreCase) >= 0;

    private string Quote(string name) => IsSqlServer ? "[" + name.Replace("]", "]]") + "]" : "\"" + name.Replace("\"", "\"\"") + "\"";

    private static IRelationalModel GetRelationalModel(DbContext db)
    {
        try
        {
            // The design-time model carries the full relational model (what migrations use).
            return db.GetService<IDesignTimeModel>().Model.GetRelationalModel();
        }
        catch (Exception)
        {
            return db.Model.GetRelationalModel();
        }
    }

    public async Task<SchemaUpgradeResult> UpgradeAsync(CancellationToken cancellationToken = default)
    {
        var result = new SchemaUpgradeResult();
        var model = GetRelationalModel(_db);
        await _db.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            await EnsureVersionTableAsync(result, cancellationToken);
            var applied = await ReadAppliedVersionsAsync(cancellationToken);
            foreach (var step in Steps.OrderBy(s => s.Version))
            {
                if (applied.Contains(step.Version))
                {
                    continue;
                }
                _logger.LogInformation("Applying schema step {Version}: {Description}", step.Version, step.Description);
                foreach (var tableName in step.Tables)
                {
                    await EnsureTableAsync(model, tableName, result, cancellationToken);
                }
                foreach (var column in step.Columns)
                {
                    await EnsureColumnAsync(model, column, result, cancellationToken);
                }
                foreach (var tableName in step.IndexTables)
                {
                    await EnsureIndexesAsync(model, tableName, result, cancellationToken);
                }
                await RecordVersionAsync(step, cancellationToken);
                result.AppliedVersions.Add(step.Version);
                applied.Add(step.Version);
            }
            // An index that could not be created when its step ran (duplicates in the data, a table
            // or column that a later step adds) is tried again here, in this run and on every later
            // start: each one is guarded by an existence check, and a failure is still only a warning.
            foreach (var tableName in Steps.SelectMany(s => s.IndexTables).Distinct(StringComparer.Ordinal).ToList())
            {
                try
                {
                    await EnsureIndexesAsync(model, tableName, result, cancellationToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "Could not check the indexes of table {Table}", tableName);
                    result.Warnings.Add("Indexes of " + tableName + " could not be checked: " + ex.Message);
                }
            }
            result.CurrentVersion = applied.Count == 0 ? 0 : applied.Max();
            await LogDriftAsync(model, cancellationToken);
        }
        finally
        {
            await _db.Database.CloseConnectionAsync();
        }
        return result;
    }

    // ---------- version table ----------

    private async Task EnsureVersionTableAsync(SchemaUpgradeResult result, CancellationToken cancellationToken)
    {
        if (await TableExistsAsync(SchemaVersionsTable, cancellationToken))
        {
            return;
        }
        var sql = IsSqlServer
            ? "CREATE TABLE [SchemaVersion] ([Version] int NOT NULL, [Description] nvarchar(400) NOT NULL, [AppliedAt] datetime2 NOT NULL, CONSTRAINT [PK_SchemaVersion] PRIMARY KEY ([Version]))"
            : "CREATE TABLE IF NOT EXISTS \"SchemaVersion\" (\"Version\" INTEGER NOT NULL, \"Description\" TEXT NOT NULL, \"AppliedAt\" TEXT NOT NULL, CONSTRAINT \"PK_SchemaVersion\" PRIMARY KEY (\"Version\"))";
        await ExecuteAsync(sql, cancellationToken);
        result.Statements.Add(sql);
    }

    private const string SchemaVersionsTable = "SchemaVersion";

    private async Task<HashSet<int>> ReadAppliedVersionsAsync(CancellationToken cancellationToken)
    {
        var versions = new HashSet<int>();
        using var command = CreateCommand("SELECT " + Quote("Version") + " FROM " + Quote(SchemaVersionsTable));
        using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            versions.Add(Convert.ToInt32(reader.GetValue(0), CultureInfo.InvariantCulture));
        }
        return versions;
    }

    private async Task RecordVersionAsync(Step step, CancellationToken cancellationToken)
    {
        using var command = CreateCommand(
            "INSERT INTO " + Quote(SchemaVersionsTable) + " (" + Quote("Version") + ", " + Quote("Description") + ", " + Quote("AppliedAt") + ") VALUES (@version, @description, @appliedAt)");
        AddParameter(command, "@version", step.Version);
        AddParameter(command, "@description", step.Description.Length > 400 ? step.Description.Substring(0, 400) : step.Description);
        AddParameter(command, "@appliedAt", DateTime.UtcNow);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>The versions recorded in the database (for tests and the runbook check).</summary>
    public async Task<List<int>> GetRecordedVersionsAsync(CancellationToken cancellationToken = default)
    {
        await _db.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            if (!await TableExistsAsync(SchemaVersionsTable, cancellationToken))
            {
                return new List<int>();
            }
            var list = new List<int>();
            using var command = CreateCommand("SELECT " + Quote("Version") + " FROM " + Quote(SchemaVersionsTable) + " ORDER BY " + Quote("Version"));
            using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                list.Add(Convert.ToInt32(reader.GetValue(0), CultureInfo.InvariantCulture));
            }
            return list;
        }
        finally
        {
            await _db.Database.CloseConnectionAsync();
        }
    }

    // ---------- tables, columns, indexes ----------

    private static ITable FindTable(IRelationalModel model, string tableName)
    {
        var table = model.Tables.FirstOrDefault(t => string.Equals(t.Name, tableName, StringComparison.Ordinal));
        if (table is null)
        {
            throw new InvalidOperationException("Schema step refers to table '" + tableName + "', which is not in the EF model.");
        }
        return table;
    }

    private async Task EnsureTableAsync(IRelationalModel model, string tableName, SchemaUpgradeResult result, CancellationToken cancellationToken)
    {
        if (await TableExistsAsync(tableName, cancellationToken))
        {
            return;
        }
        var table = FindTable(model, tableName);
        var sql = new StringBuilder();
        sql.Append(IsSqlServer ? "CREATE TABLE " : "CREATE TABLE IF NOT EXISTS ").Append(Quote(table.Name)).Append(" (");
        var first = true;
        foreach (var column in table.Columns)
        {
            if (!first)
            {
                sql.Append(", ");
            }
            first = false;
            sql.Append(Quote(column.Name)).Append(' ').Append(column.StoreType).Append(column.IsNullable ? " NULL" : " NOT NULL");
        }
        var key = table.PrimaryKey;
        if (key is not null)
        {
            sql.Append(", CONSTRAINT ").Append(Quote(key.Name)).Append(" PRIMARY KEY (")
                .Append(string.Join(", ", key.Columns.Select(c => Quote(c.Name)))).Append(')');
        }
        sql.Append(')');
        var text = sql.ToString();
        await ExecuteAsync(text, cancellationToken);
        result.Statements.Add(text);
    }

    private async Task EnsureColumnAsync(IRelationalModel model, ColumnRef reference, SchemaUpgradeResult result, CancellationToken cancellationToken)
    {
        if (!await TableExistsAsync(reference.Table, cancellationToken))
        {
            // A table the model knows but the database does not have: create it whole.
            await EnsureTableAsync(model, reference.Table, result, cancellationToken);
            return;
        }
        if (await ColumnExistsAsync(reference.Table, reference.Column, cancellationToken))
        {
            return;
        }
        var table = FindTable(model, reference.Table);
        var column = table.Columns.FirstOrDefault(c => string.Equals(c.Name, reference.Column, StringComparison.Ordinal));
        if (column is null)
        {
            throw new InvalidOperationException("Schema step refers to column '" + reference.Table + "." + reference.Column + "', which is not in the EF model.");
        }

        string sql;
        if (column.IsNullable)
        {
            sql = IsSqlServer
                ? "ALTER TABLE " + Quote(table.Name) + " ADD " + Quote(column.Name) + " " + column.StoreType + " NULL"
                : "ALTER TABLE " + Quote(table.Name) + " ADD COLUMN " + Quote(column.Name) + " " + column.StoreType + " NULL";
        }
        else
        {
            var defaultValue = DefaultFor(table.Name, column);
            sql = IsSqlServer
                ? "ALTER TABLE " + Quote(table.Name) + " ADD " + Quote(column.Name) + " " + column.StoreType + " NOT NULL CONSTRAINT "
                    + Quote("DF_" + table.Name + "_" + column.Name) + " DEFAULT " + defaultValue
                : "ALTER TABLE " + Quote(table.Name) + " ADD COLUMN " + Quote(column.Name) + " " + column.StoreType + " NOT NULL DEFAULT " + defaultValue;
        }
        await ExecuteAsync(sql, cancellationToken);
        result.Statements.Add(sql);
    }

    private static Type ClrTypeOf(IColumn column)
    {
        var mapping = column.PropertyMappings.FirstOrDefault();
        var type = mapping?.Property.ClrType ?? typeof(string);
        return Nullable.GetUnderlyingType(type) ?? type;
    }

    /// <summary>A SQL literal used as the value of existing rows for a new NOT NULL column.</summary>
    private string DefaultFor(string tableName, IColumn column)
    {
        if (DefaultOverrides.TryGetValue(tableName + "." + column.Name, out var overridden))
        {
            return overridden;
        }
        var type = ClrTypeOf(column);
        if (type == typeof(bool) || type == typeof(int) || type == typeof(long) || type == typeof(short)
            || type == typeof(double) || type == typeof(float) || type.IsEnum)
        {
            return "0";
        }
        if (type == typeof(decimal))
        {
            return IsSqlServer ? "0" : "'0.0'";
        }
        if (type == typeof(Guid))
        {
            return "'00000000-0000-0000-0000-000000000000'";
        }
        if (type == typeof(DateOnly))
        {
            return "'0001-01-01'";
        }
        if (type == typeof(DateTime))
        {
            return IsSqlServer ? "'0001-01-01T00:00:00'" : "'0001-01-01 00:00:00'";
        }
        if (type == typeof(byte[]))
        {
            return IsSqlServer ? "0x" : "X''";
        }
        return IsSqlServer ? "N''" : "''";
    }

    private async Task EnsureIndexesAsync(IRelationalModel model, string tableName, SchemaUpgradeResult result, CancellationToken cancellationToken)
    {
        if (!await TableExistsAsync(tableName, cancellationToken))
        {
            return;
        }
        var table = FindTable(model, tableName);
        foreach (var index in table.Indexes)
        {
            if (await IndexExistsAsync(index.Name, cancellationToken))
            {
                continue;
            }
            var missingColumn = false;
            foreach (var column in index.Columns)
            {
                if (!await ColumnExistsAsync(tableName, column.Name, cancellationToken))
                {
                    missingColumn = true;
                }
            }
            if (missingColumn)
            {
                result.Warnings.Add("Index " + index.Name + " skipped: a column is missing.");
                continue;
            }
            var columnList = string.Join(", ", index.Columns.Select(c => Quote(c.Name)));
            var hasFilter = !string.IsNullOrWhiteSpace(index.Filter);
            if (index.IsUnique)
            {
                // Rows that already break the rule: say so plainly and leave the index out, instead
                // of letting the CREATE statement fail.
                try
                {
                    var check = "SELECT COUNT(*) FROM (SELECT " + columnList + " FROM " + Quote(table.Name)
                        + (hasFilter ? " WHERE " + index.Filter : "")
                        + " GROUP BY " + columnList + " HAVING COUNT(*) > 1) AS " + Quote("d");
                    using var checkCommand = CreateCommand(check);
                    var duplicates = await ScalarCountAsync(checkCommand, cancellationToken);
                    if (duplicates > 0)
                    {
                        _logger.LogWarning(
                            "Unique index {Index} on {Table} not created: {Count} value(s) occur more than once. Clean up the rows and restart.",
                            index.Name, table.Name, duplicates);
                        result.Warnings.Add("Index " + index.Name + " could not be created: " + duplicates.ToString(CultureInfo.InvariantCulture) + " duplicate value(s) in existing rows.");
                        continue;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // The check is only a courtesy; the CREATE statement below decides.
                    _logger.LogDebug(ex, "Duplicate check for index {Index} failed", index.Name);
                }
            }
            var sql = new StringBuilder();
            sql.Append("CREATE ").Append(index.IsUnique ? "UNIQUE " : "").Append("INDEX ")
                .Append(IsSqlServer ? "" : "IF NOT EXISTS ")
                .Append(Quote(index.Name)).Append(" ON ").Append(Quote(table.Name)).Append(" (")
                .Append(columnList).Append(')');
            if (hasFilter)
            {
                sql.Append(" WHERE ").Append(index.Filter);
            }
            var text = sql.ToString();
            try
            {
                if (IsSqlServer && hasFilter)
                {
                    // A filtered index can only be created (and its table only be written) by a
                    // session with these options. They are the SqlClient defaults; stated here so the
                    // statement does not depend on how the connection was configured.
                    await ExecuteAsync(FilteredIndexSetOptions, cancellationToken);
                }
                await ExecuteAsync(text, cancellationToken);
                result.Statements.Add(text);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // For example duplicates in old data under a new unique index. The app still works;
                // the index is missing until the data is cleaned up and the app restarts.
                _logger.LogWarning(ex, "Could not create index {Index}", index.Name);
                result.Warnings.Add("Index " + index.Name + " could not be created: " + ex.Message);
            }
        }
    }

    private const string FilteredIndexSetOptions =
        "SET ANSI_NULLS ON; SET ANSI_PADDING ON; SET ANSI_WARNINGS ON; SET ARITHABORT ON; "
        + "SET CONCAT_NULL_YIELDS_NULL ON; SET QUOTED_IDENTIFIER ON; SET NUMERIC_ROUNDABORT OFF;";

    /// <summary>Logs model tables or columns that are still missing after all steps (a step was forgotten).</summary>
    private async Task LogDriftAsync(IRelationalModel model, CancellationToken cancellationToken)
    {
        foreach (var table in model.Tables)
        {
            if (!await TableExistsAsync(table.Name, cancellationToken))
            {
                _logger.LogError("Schema drift: table {Table} is in the model but not in the database. Add a schema step.", table.Name);
                continue;
            }
            foreach (var column in table.Columns)
            {
                if (!await ColumnExistsAsync(table.Name, column.Name, cancellationToken))
                {
                    _logger.LogError("Schema drift: column {Table}.{Column} is in the model but not in the database. Add a schema step.", table.Name, column.Name);
                }
            }
        }
    }

    // ---------- catalog queries ----------

    private async Task<bool> TableExistsAsync(string tableName, CancellationToken cancellationToken)
    {
        var sql = IsSqlServer
            ? "SELECT COUNT(*) FROM INFORMATION_SCHEMA.TABLES WHERE TABLE_NAME = @name"
            : "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = @name";
        using var command = CreateCommand(sql);
        AddParameter(command, "@name", tableName);
        return await ScalarCountAsync(command, cancellationToken) > 0;
    }

    private async Task<bool> ColumnExistsAsync(string tableName, string columnName, CancellationToken cancellationToken)
    {
        var sql = IsSqlServer
            ? "SELECT COUNT(*) FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = @table AND COLUMN_NAME = @column"
            : "SELECT COUNT(*) FROM pragma_table_info(@table) WHERE name = @column";
        using var command = CreateCommand(sql);
        AddParameter(command, "@table", tableName);
        AddParameter(command, "@column", columnName);
        return await ScalarCountAsync(command, cancellationToken) > 0;
    }

    private async Task<bool> IndexExistsAsync(string indexName, CancellationToken cancellationToken)
    {
        var sql = IsSqlServer
            ? "SELECT COUNT(*) FROM sys.indexes WHERE name = @name"
            : "SELECT COUNT(*) FROM sqlite_master WHERE type = 'index' AND name = @name";
        using var command = CreateCommand(sql);
        AddParameter(command, "@name", indexName);
        return await ScalarCountAsync(command, cancellationToken) > 0;
    }

    private static async Task<long> ScalarCountAsync(DbCommand command, CancellationToken cancellationToken)
    {
        var value = await command.ExecuteScalarAsync(cancellationToken);
        return value is null || value is DBNull ? 0 : Convert.ToInt64(value, CultureInfo.InvariantCulture);
    }

    private DbCommand CreateCommand(string sql)
    {
        var command = _db.Database.GetDbConnection().CreateCommand();
        command.CommandText = sql;
        return command;
    }

    private static void AddParameter(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    private async Task ExecuteAsync(string sql, CancellationToken cancellationToken)
    {
        using var command = CreateCommand(sql);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
