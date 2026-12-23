using System.Globalization;
using System.Text;
using System.Text.Json;
using Dafa.Contracts.Core.Abstractions;
using Dafa.Contracts.Core.Common;
using Dafa.Contracts.Core.Domain;
using Dafa.Contracts.Core.Dtos;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace Dafa.Contracts.Core.Services;

/// <summary>
/// Canonical values of audit changes (CONTRACT_V5 section 5): date yyyy-MM-dd, datetime ISO 8601,
/// number and money as invariant decimals, bool true/false, ref as the display name (never an id),
/// list as display names joined with "; ", text as is. The frontend formats them for people.
/// </summary>
public static class AuditFormat
{
    public const int MaxValueLength = 500;
    public const string Secret = "••••";

    public const string TypeText = "text";
    public const string TypeDate = "date";
    public const string TypeDateTime = "datetime";
    public const string TypeNumber = "number";
    public const string TypeMoney = "money";
    public const string TypeBool = "bool";
    public const string TypeRef = "ref";
    public const string TypeList = "list";

    public static string Date(DateOnly value) => value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static string DateTimeText(DateTime value) =>
        DateTime.SpecifyKind(value, DateTimeKind.Utc).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    /// <summary>1250000.50 -> "1250000.5" (invariant, no thousands separators, no trailing zeros).</summary>
    public static string Number(decimal value) => value.ToString("0.######", CultureInfo.InvariantCulture);

    public static string Bool(bool value) => value ? "true" : "false";

    public static string? Shorten(string? value)
    {
        if (value is null)
        {
            return null;
        }
        return value.Length > MaxValueLength ? value.Substring(0, MaxValueLength - 3) + "..." : value;
    }

    public static string? JoinList(IEnumerable<string?> parts)
    {
        var list = parts.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!).ToList();
        return list.Count == 0 ? null : string.Join("; ", list);
    }

    /// <summary>A scalar as canonical text with its type; null text for null and for empty text.</summary>
    public static (string? Text, string Type) Scalar(object? value)
    {
        switch (value)
        {
            case null: return (null, TypeText);
            case string text: return (string.IsNullOrWhiteSpace(text) ? null : text, TypeText);
            case bool flag: return (Bool(flag), TypeBool);
            case DateOnly date: return (Date(date), TypeDate);
            case DateTime dateTime: return (DateTimeText(dateTime), TypeDateTime);
            case decimal number: return (Number(number), TypeNumber);
            case double real: return (real.ToString("0.######", CultureInfo.InvariantCulture), TypeNumber);
            case float small: return (small.ToString("0.######", CultureInfo.InvariantCulture), TypeNumber);
            case int whole: return (whole.ToString(CultureInfo.InvariantCulture), TypeNumber);
            case long big: return (big.ToString(CultureInfo.InvariantCulture), TypeNumber);
            case byte[] bytes: return (bytes.Length == 0 ? null : "File (" + bytes.Length.ToString(CultureInfo.InvariantCulture) + " bytes)", TypeText);
            default: return (Convert.ToString(value, CultureInfo.InvariantCulture), TypeText);
        }
    }

    private static readonly HashSet<string> DateFields = new(StringComparer.Ordinal) { "startDate", "endDate", "signedDate", "priceAdjustmentDate", "noticeDeadline", "dueDate" };
    private static readonly HashSet<string> MoneyFields = new(StringComparer.Ordinal) { "annualValue", "totalValue" };
    private static readonly HashSet<string> NumberFields = new(StringComparer.Ordinal) { "noticePeriodDays", "renewalMonths" };
    private static readonly HashSet<string> BoolFields = new(StringComparer.Ordinal) { "autoRenew", "changeOfControl" };
    private static readonly HashSet<string> RefFields = new(StringComparer.Ordinal) { "type", "entity", "department", "owner", "delegate", "responsible", "counterparty", "counterpartyName" };

    /// <summary>The value type of a release 3 contract change, from its field key.</summary>
    public static string TypeOfContractField(string field)
    {
        if (DateFields.Contains(field)) return TypeDate;
        if (MoneyFields.Contains(field)) return TypeMoney;
        if (NumberFields.Contains(field)) return TypeNumber;
        if (BoolFields.Contains(field)) return TypeBool;
        if (RefFields.Contains(field) || (field.EndsWith("Id", StringComparison.Ordinal) && !field.StartsWith("cf.", StringComparison.Ordinal))) return TypeRef;
        return TypeText;
    }

    /// <summary>
    /// The stored changes of an audit event as the API shape. Events from before release 5 without
    /// data give an empty list; release 3 contract changes ({field,label,old,new} without a type)
    /// are mapped: "" and "(empty)" to null, Yes/No to true/false, the type from the field key.
    /// </summary>
    public static List<AuditChangeDto> Read(string? dataJson)
    {
        var result = new List<AuditChangeDto>();
        if (string.IsNullOrWhiteSpace(dataJson) || !dataJson.TrimStart().StartsWith("[", StringComparison.Ordinal))
        {
            return result;
        }
        var changes = JsonDefaults.ReadList<FieldChangeDto>(dataJson);
        var currency = changes.FirstOrDefault(c => c is not null && c.Field == "currency")?.New;
        foreach (var change in changes)
        {
            if (change is null || string.IsNullOrWhiteSpace(change.Field))
            {
                continue;
            }
            var legacy = string.IsNullOrEmpty(change.Type);
            var type = legacy ? TypeOfContractField(change.Field) : change.Type!;
            var dto = new AuditChangeDto
            {
                Field = change.Field,
                Label = string.IsNullOrWhiteSpace(change.Label) ? TemplateCatalog.LabelFor(change.Field) : change.Label,
                From = legacy ? Legacy(change.Old, type) : (string.IsNullOrEmpty(change.Old) ? null : change.Old),
                To = legacy ? Legacy(change.New, type) : (string.IsNullOrEmpty(change.New) ? null : change.New),
                Type = type
            };
            if (type == TypeMoney)
            {
                dto.Currency = !string.IsNullOrEmpty(change.Currency) ? change.Currency : (string.IsNullOrWhiteSpace(currency) ? null : currency);
            }
            result.Add(dto);
        }
        return result;
    }

    /// <summary>A value as the contract diff of release 3 wrote it, in canonical form.</summary>
    private static string? Legacy(string? stored, string type)
    {
        if (string.IsNullOrEmpty(stored) || stored == "(empty)")
        {
            return null;
        }
        if (type == TypeBool)
        {
            if (stored == "Yes") return "true";
            if (stored == "No") return "false";
        }
        if (type == TypeDate && stored == "open-ended")
        {
            return null;
        }
        if (type == TypeMoney || type == TypeNumber)
        {
            // The diff writes invariant numbers, possibly with thousands separators.
            var plain = stored.Replace(",", "").Replace(" ", "");
            if (decimal.TryParse(plain, NumberStyles.Number, CultureInfo.InvariantCulture, out var number))
            {
                return Number(number);
            }
        }
        return stored;
    }
}

/// <summary>
/// Release 5: gives administration and settings audit events their structured changes
/// (AuditEvent.DataJson as a JSON array of { field, label, old, new }, the format contract updates
/// already use). Called by the DbContext just before every asynchronous save: it reads the rows
/// that are about to be inserted, updated or deleted from the change tracker, formats the old and
/// new values for people (names instead of ids, dates, money, Yes/No) and attaches them to the
/// audit event(s) added in the same unit of work. One place, so no admin service can forget it.
///
/// Only audit events WITHOUT a contract and without data of their own are filled: contract events
/// keep the changes their service wrote (version comparison reads those).
/// A failure here never stops the save: the event then simply has no structured changes.
/// </summary>
public static class AuditChangeCollector
{
    public const int MaxChanges = 200;

    private enum ValueKind
    {
        Plain, User, Entity, Department, ContractType, Category, UserList, EntityListJson, TypeListJson, DepartmentListJson,
        TextListJson, TextList, Roles, Stages, Json, Channels, File, MoneyDkk, Secret, ContractMoney, ContractRef
    }

    private sealed class PropertyRule
    {
        public PropertyRule(string label, ValueKind kind = ValueKind.Plain, string? key = null)
        {
            Label = label;
            Kind = kind;
            Key = key;
        }

        /// <summary>The field key when it is not the property name in camelCase.</summary>
        public string? Key { get; }
        public string Label { get; }
        public ValueKind Kind { get; }
    }

    private sealed class EntityRule
    {
        public EntityRule(string kind, string label, Func<object, Names, string> name)
        {
            Kind = kind;
            Label = label;
            Name = name;
        }

        public string Kind { get; }
        public string Label { get; }
        public Func<object, Names, string> Name { get; }
        public Dictionary<string, PropertyRule> Properties { get; } = new(StringComparer.Ordinal);
        public HashSet<string> Hidden { get; } = new(StringComparer.Ordinal);
        /// <summary>Set for rows that belong to a contract: their changes go to audit events of that contract only.</summary>
        public Func<object, Guid>? ContractIdOf { get; private set; }

        public EntityRule OfContract(Func<object, Guid> contractIdOf)
        {
            ContractIdOf = contractIdOf;
            return this;
        }

        public EntityRule With(string property, string label, ValueKind kind = ValueKind.Plain, string? key = null)
        {
            Properties[property] = new PropertyRule(label, kind, key);
            return this;
        }

        public EntityRule Hide(params string[] properties)
        {
            foreach (var property in properties)
            {
                Hidden.Add(property);
            }
            return this;
        }
    }

    /// <summary>Names of the rows that ids refer to, loaded once per save and only when needed.</summary>
    private sealed class Names
    {
        public Dictionary<Guid, string> Users { get; } = new();
        public Dictionary<Guid, string> Entities { get; } = new();
        public Dictionary<Guid, string> Departments { get; } = new();
        public Dictionary<Guid, string> Types { get; } = new();
        public Dictionary<Guid, string> Categories { get; } = new();
        public Dictionary<Guid, string> Contracts { get; } = new();
        public Dictionary<Guid, string> Tags { get; } = new();

        public string Contract(Guid id) => Contracts.TryGetValue(id, out var name) ? name : "Another contract";
        public string Tag(Guid id) => Tags.TryGetValue(id, out var name) ? name : "Unknown tag";

        public string User(Guid id) => Users.TryGetValue(id, out var name) ? name : "Unknown user";
        public string Entity(Guid id) => Entities.TryGetValue(id, out var name) ? name : "Unknown legal entity";
        public string Department(Guid id) => Departments.TryGetValue(id, out var name) ? name : "Unknown department";
        public string Type(Guid id) => Types.TryGetValue(id, out var name) ? name : "Unknown contract type";
        public string Category(Guid id) => Categories.TryGetValue(id, out var name) ? name : "Unknown category";

        /// <summary>The name behind an id of unknown kind (ids inside settings documents), or null.</summary>
        public string? Any(Guid id)
        {
            if (Users.TryGetValue(id, out var user)) return user;
            if (Entities.TryGetValue(id, out var entity)) return entity;
            if (Departments.TryGetValue(id, out var department)) return department;
            if (Types.TryGetValue(id, out var type)) return type;
            if (Categories.TryGetValue(id, out var category)) return category;
            return null;
        }
    }

    private static readonly string[] AlwaysHidden = { "Id", "Version", "UpdatedAt", "CreatedAt" };

    private static readonly Dictionary<Type, EntityRule> Rules = BuildRules();

    private static Dictionary<Type, EntityRule> BuildRules()
    {
        var rules = new Dictionary<Type, EntityRule>();

        rules[typeof(AppUser)] = new EntityRule("user", "User", (row, _) => ((AppUser)row).Name)
            .With("Roles", "Roles", ValueKind.Roles)
            .With("IsGroupManagement", "Group management")
            .With("GroupFunction", "Group function")
            .With("IsActive", "Active")
            .With("JobTitle", "Job title")
            .With("Email", "E-mail")
            .With("CanSendForSignature", "May send for signature")
            .With("SignatureEntityIdsJson", "Signing limited to legal entities", ValueKind.EntityListJson)
            .With("HomeEntityId", "Home legal entity", ValueKind.Entity)
            .With("ExternalId", "Directory id")
            .Hide("LastSignInAt");

        rules[typeof(LegalEntity)] = new EntityRule("entity", "Legal entity", (row, _) => ((LegalEntity)row).Name)
            .With("IsActive", "Active")
            .With("SortOrder", "Order")
            .With("SharePointSiteUrl", "SharePoint site")
            .With("SharePointSiteId", "SharePoint site id")
            .With("ManagementGroupId", "Management group id")
            .With("ManagementGroupName", "Management group")
            .With("LinkStatus", "Link state")
            .With("LinkMessage", "Link message")
            .Hide("LinkCheckedAt");

        rules[typeof(Department)] = new EntityRule("department", "Department", (row, _) => ((Department)row).Name)
            .With("IsActive", "Active")
            .With("SortOrder", "Order")
            .With("LibraryName", "Document library")
            .With("GroupId", "Group id")
            .With("GroupName", "Group")
            .With("LinkStatus", "Link state")
            .With("LinkMessage", "Link message")
            .Hide("LinkCheckedAt");

        rules[typeof(ContractType)] = new EntityRule("contractType", "Contract type", (row, _) => ((ContractType)row).Name)
            .With("Side", "Contract category")
            .With("IsActive", "Active")
            .With("SortOrder", "Order");

        rules[typeof(CustomFieldDefinition)] = new EntityRule("customField", "Custom field", (row, _) => ((CustomFieldDefinition)row).Label)
            .With("FieldType", "Type")
            .With("ContractTypeIdsJson", "Contract types", ValueKind.TypeListJson)
            .With("DepartmentIdsJson", "Departments", ValueKind.DepartmentListJson)
            .With("OptionsJson", "Options", ValueKind.TextListJson)
            .With("HelpText", "Help text")
            .With("SortOrder", "Order")
            .With("ShowInRegister", "Shown in the register")
            .With("ShowInFilters", "Shown in filters")
            .With("IsActive", "Active");

        rules[typeof(ContractTypeFieldRule)] = new EntityRule("fieldRule", "Field rule",
                (row, names) => names.Type(((ContractTypeFieldRule)row).ContractTypeId) + ", " + TemplateCatalog.LabelFor(((ContractTypeFieldRule)row).Field).ToLowerInvariant())
            .With("ContractTypeId", "Contract type", ValueKind.ContractType)
            .With("DefaultValue", "Default value");

        rules[typeof(ApprovalRule)] = new EntityRule("approvalRule", "Approval rule", (row, _) => ((ApprovalRule)row).Name)
            .With("EntityId", "Legal entity", ValueKind.Entity)
            .With("TypeId", "Contract type", ValueKind.ContractType)
            .With("DepartmentId", "Department", ValueKind.Department)
            .With("Side", "Contract category")
            .With("MinValue", "From value", ValueKind.MoneyDkk)
            .With("MaxValue", "Below value", ValueKind.MoneyDkk)
            .With("IsActive", "Active")
            .With("StagesJson", "Stages", ValueKind.Stages);

        rules[typeof(ReminderSettings)] = new EntityRule("reminderSettings", "Reminder settings", (_, _) => "Default reminders")
            .With("NoticeDays", "Notice reminders (days before the deadline)", ValueKind.TextList)
            .With("EscalationDays", "Escalation (days before the deadline)")
            .With("ObligationDays", "Task and obligation reminder (days before due)");

        rules[typeof(ReminderSchedule)] = new EntityRule("reminderSchedule", "Reminder schedule",
                (row, names) => names.Type(((ReminderSchedule)row).ContractTypeId))
            .With("ContractTypeId", "Contract type", ValueKind.ContractType)
            .With("NoticeDays", "Notice reminders (days before the deadline)", ValueKind.TextList)
            .With("EscalationDays", "Escalation (days before the deadline)")
            .With("ObligationDays", "Task and obligation reminder (days before due)");

        rules[typeof(NotificationSetting)] = new EntityRule("notification", "Notification",
                (row, _) => NotificationCatalog.Find(((NotificationSetting)row).EventType)?.Label ?? ((NotificationSetting)row).EventType)
            .With("EventType", "Event")
            .With("Channels", "Channels", ValueKind.Channels)
            .With("Recipients", "Recipients", ValueKind.TextList)
            .With("ExtraRecipientIds", "Extra recipients", ValueKind.UserList)
            .With("SubjectTemplate", "Subject")
            .With("BodyTemplate", "Text");

        rules[typeof(ContractTemplate)] = new EntityRule("template", "Template", (row, _) => ((ContractTemplate)row).Name)
            .With("TypeId", "Contract type", ValueKind.ContractType)
            .With("CategoryId", "Category", ValueKind.Category)
            .With("ContractTypeIdsJson", "Contract types", ValueKind.TypeListJson)
            .With("FileName", "File name")
            .With("Content", "File", ValueKind.File)
            .With("IsActive", "Active");

        rules[typeof(TemplateCategory)] = new EntityRule("templateCategory", "Template category", (row, _) => ((TemplateCategory)row).Name)
            .With("SortOrder", "Order")
            .With("IsActive", "Active");

        rules[typeof(RetentionRule)] = new EntityRule("retention", "Retention rule", (row, names) => names.Type(((RetentionRule)row).TypeId))
            .With("TypeId", "Contract type", ValueKind.ContractType)
            .With("ReviewerDepartmentId", "Reviewing department", ValueKind.Department);

        rules[typeof(BrandingAsset)] = new EntityRule("branding", "Branding", (row, _) => "Logo (" + ((BrandingAsset)row).Kind + ")")
            .With("Kind", "Variant")
            .With("FileName", "File name")
            .With("ContentType", "File type")
            .With("Size", "Size (bytes)")
            .With("Content", "File", ValueKind.File)
            .Hide("ETag", "UpdatedById");

        rules[typeof(AppSetting)] = new EntityRule("settings", "Settings", (row, _) => SettingName(((AppSetting)row).Key))
            .With("Value", "Value", ValueKind.Json)
            .Hide("Key");

        rules[typeof(SyncSource)] = new EntityRule("syncSource", "Sync source", (row, _) => ((SyncSource)row).Name)
            .With("WorkspaceId", "Workspace id")
            .With("DatasetId", "Dataset id")
            .With("DaxQuery", "DAX query")
            .With("TableName", "Table")
            .With("ConnectionName", "Connection")
            .With("SqlQuery", "SQL query")
            .With("MappingJson", "Mapping", ValueKind.Json)
            .With("OptionsJson", "Options", ValueKind.Json)
            .With("DayOfWeek", "Day of week")
            .With("IsActive", "Active")
            .Hide("NextRunAt", "LastRunId");

        rules[typeof(HolidayCover)] = new EntityRule("cover", "Holiday cover", (row, names) => names.User(((HolidayCover)row).UserId))
            .With("UserId", "Person away", ValueKind.User, "user")
            .With("DeputyId", "Deputy", ValueKind.User, "deputy")
            .With("FromDate", "From", ValueKind.Plain, "from")
            .With("ToDate", "To", ValueKind.Plain, "to")
            .Hide("CreatedById");

        rules[typeof(SavedView)] = new EntityRule("view", "Saved view", (row, _) => ((SavedView)row).Name)
            .With("OwnerId", "Created by", ValueKind.User)
            .With("Scope", "Sharing")
            .With("ColumnsJson", "Columns", ValueKind.TextListJson)
            .With("QueryJson", "Filter", ValueKind.Json)
            .With("IsDefault", "My default view");

        rules[typeof(CurrencyDefinition)] = new EntityRule("currency", "Currency", (row, _) => ((CurrencyDefinition)row).Code)
            .With("RateToDkk", "Rate to DKK")
            .With("IsActive", "Active")
            .With("SortOrder", "Order");

        rules[typeof(Tag)] = new EntityRule("tag", "Tag", (row, _) => ((Tag)row).Name);
        rules[typeof(PaymentTerm)] = new EntityRule("paymentTerm", "Payment term", (row, _) => ((PaymentTerm)row).Name)
            .With("IsActive", "Active")
            .With("SortOrder", "Order")
            .Hide("UpdatedAt");

        rules[typeof(StandardRule)] = new EntityRule("standardRule", "DAFA standard rule", (row, _) => StandardFields.BuiltIn.FirstOrDefault(f => f.Key == ((StandardRule)row).Field)?.Label ?? ((StandardRule)row).Field)
            .With("Operator", "Limit")
            .With("MinValue", "Lower limit")
            .With("MaxValue", "Upper limit")
            .With("ValuesJson", "Accepted values", ValueKind.TextListJson)
            .With("Side", "Category")
            .With("TypeId", "Document type", ValueKind.ContractType)
            .With("EntityId", "Legal entity", ValueKind.Entity)
            .With("DepartmentId", "Department", ValueKind.Department)
            .With("ReasonRequired", "Reason required")
            .With("IsActive", "Active")
            .Hide("UpdatedAt");

        rules[typeof(JobSchedule)] = new EntityRule("job", "Job", (row, _) => ((JobSchedule)row).JobKey)
            .With("DayOfWeek", "Day of week")
            .Hide("JobKey", "LastRunAt", "LastStatus", "LastMessage", "LastDurationMs", "NextRunAt");

        rules[typeof(Supplier)] = new EntityRule("counterparty", "Counterparty", (row, _) => ((Supplier)row).Name)
            .With("ExternalId", "ERP vendor no")
            .With("ErpCustomerNo", "ERP customer no")
            .With("VatNo", "VAT no")
            .With("IsActive", "Active")
            .With("MergedIntoId", "Merged into (id)");

        // Rows of a contract: attached to audit events of that contract that carry no changes of their own.
        rules[typeof(Contract)] = new EntityRule("contract", "Contract", (row, _) => ((Contract)row).ContractNo)
            .OfContract(row => ((Contract)row).Id)
            .With("ContractNo", "Contract no")
            .With("TypeId", "Type", ValueKind.ContractType)
            .With("CounterpartyName", "Counterparty")
            .With("EntityId", "Legal entity", ValueKind.Entity)
            .With("DepartmentId", "Department", ValueKind.Department)
            .With("OwnerId", "Owner", ValueKind.User)
            .With("DelegateId", "Delegate", ValueKind.User)
            .With("ResponsibleId", "Responsible", ValueKind.User)
            .With("NoticePeriodDays", "Notice period (days)")
            .With("AutoRenew", "Auto-renew")
            .With("RenewalMonths", "Renewal period (months)")
            .With("AnnualValue", "Annual value", ValueKind.ContractMoney)
            .With("TotalValue", "Total value", ValueKind.ContractMoney)
            .With("RenewalComment", "Renewal comment")
            .With("ExternalRef", "External reference")
            .With("LiabilityCapMonths", "Liability cap (months of fees)")
            .Hide("SupplierId", "DeviationsJson", "DeviationReasonsJson", "CreatedById", "StoreDriveId", "StoreFolderId", "StoreFolderUrl",
                "RenewalDecidedById", "RenewalDecidedAt", "LastRenewedDeadline");

        rules[typeof(Obligation)] = new EntityRule("obligation", "Task or obligation", (row, _) => ((Obligation)row).Description)
            .OfContract(row => ((Obligation)row).ContractId)
            .With("ResponsibleId", "Responsible", ValueKind.User)
            .With("FrequencyMonths", "Repeats every (months)")
            .With("LastCompletedAt", "Last completed")
            .Hide("ContractId");

        rules[typeof(ContractLink)] = new EntityRule("link", "Link", (_, _) => "Link")
            .OfContract(row => ((ContractLink)row).FromId)
            .With("Kind", "Link type")
            .With("ToId", "Linked contract", ValueKind.ContractRef)
            .Hide("FromId");

        rules[typeof(ApprovalStep)] = new EntityRule("approvalStep", "Approval step", (row, _) => ((ApprovalStep)row).RoleLabel)
            .OfContract(row => ((ApprovalStep)row).ContractId)
            .With("ApproverId", "Approver", ValueKind.User)
            .With("Status", "Step status")
            .With("Comment", "Comment")
            .Hide("InstanceId", "ContractId", "StageOrder", "OriginalApproverId", "RoleLabel", "ActivatedAt", "DecidedAt");

        return rules;
    }

    private static string SettingName(string key)
    {
        switch (key)
        {
            case AppSettingsStore.Key: return "General settings";
            case AppSettingsStore.DigestDefaultKey: return "Default digest";
            default:
                return key.IndexOf("esign", StringComparison.OrdinalIgnoreCase) >= 0 ? "E-signature settings" : TemplateCatalog.LabelFor(key);
        }
    }

    /// <summary>
    /// Whether an audit event gets automatic changes: no data of its own, and not one of
    /// the bulk actions (imports and jobs write many rows per event; their own text says what happened).
    /// </summary>
    private static bool Wanted(AuditEvent auditEvent)
    {
        if (!string.IsNullOrEmpty(auditEvent.DataJson))
        {
            return false;
        }
        var action = auditEvent.Action ?? "";
        return !action.StartsWith("import.", StringComparison.Ordinal)
            && !action.StartsWith("jobs.", StringComparison.Ordinal)
            && !action.StartsWith("job.", StringComparison.Ordinal)
            && !action.StartsWith("sync.", StringComparison.Ordinal)
            && !action.StartsWith("directory.", StringComparison.Ordinal);
    }

    public static async Task AttachAsync(DbContext context, IAppDbContext db, CancellationToken cancellationToken = default)
    {
        List<AuditEvent> events;
        try
        {
            foreach (var added in context.ChangeTracker.Entries<AuditEvent>().Where(e => e.State == EntityState.Added))
            {
                if (string.IsNullOrEmpty(added.Entity.Area))
                {
                    added.Entity.Area = AuditCatalog.AreaOf(added.Entity.Action);
                }
            }
            events = context.ChangeTracker.Entries<AuditEvent>()
                .Where(e => e.State == EntityState.Added && Wanted(e.Entity))
                .Select(e => e.Entity)
                .ToList();
        }
        catch (Exception)
        {
            return;
        }
        if (events.Count == 0)
        {
            return;
        }
        try
        {
            var groups = await CollectAsync(context, db, cancellationToken);
            if (groups.Count == 0)
            {
                return;
            }
            // A contract whose own event in this save already carries its field changes (contract.updated
            // writes them itself): the contract row is not reported a second time on a sibling event.
            var explained = context.ChangeTracker.Entries<AuditEvent>()
                .Where(e => e.State == EntityState.Added && e.Entity.ContractId is not null && !string.IsNullOrEmpty(e.Entity.DataJson))
                .Select(e => e.Entity.ContractId!.Value)
                .ToHashSet();
            groups = groups.Where(g => !(g.Kind == "Contract" && g.ContractId is not null && explained.Contains(g.ContractId.Value))).ToList();
            if (groups.Count == 0)
            {
                return;
            }
            var prefixNames = groups.Count(g => g.ContractId is null) > 1;
            var perEvent = new Dictionary<AuditEvent, List<FieldChangeDto>>();
            var subjects = new Dictionary<ChangeGroup, AuditEvent>();
            foreach (var group in groups)
            {
                // Rows of a contract go to that contract's events, settings rows to events without a contract.
                var candidates = events.Where(e => e.ContractId == group.ContractId).ToList();
                if (candidates.Count == 0)
                {
                    continue;
                }
                // Several audit events in one save: a row's changes go to the event whose text names the row.
                var target = candidates[0];
                if (candidates.Count > 1 && group.Name.Length > 0)
                {
                    target = candidates.FirstOrDefault(e => (e.Text ?? "").IndexOf(group.Name, StringComparison.OrdinalIgnoreCase) >= 0) ?? candidates[0];
                }
                subjects[group] = target;
                if (!perEvent.TryGetValue(target, out var list))
                {
                    list = new List<FieldChangeDto>();
                    perEvent[target] = list;
                }
                foreach (var change in group.Changes)
                {
                    if (list.Count >= MaxChanges)
                    {
                        break;
                    }
                    if (group.ContractId is not null && group.Kind != "Contract" && group.Name.Length > 0)
                    {
                        change.Label = group.Kind + " \"" + (group.Name.Length > 60 ? group.Name.Substring(0, 60) + "..." : group.Name) + "\": " + change.Label;
                    }
                    else if (group.ContractId is null && prefixNames && group.Name.Length > 0)
                    {
                        change.Label = group.Name + ": " + change.Label;
                    }
                    list.Add(change);
                }
            }
            foreach (var pair in perEvent)
            {
                if (pair.Value.Count > 0)
                {
                    pair.Key.DataJson = JsonDefaults.Write(pair.Value);
                }
            }
            // The subject: what was changed, when it is one thing ("User: Mette Holm").
            foreach (var auditEvent in events.Where(e => string.IsNullOrEmpty(e.Subject) && e.ContractId is null))
            {
                var mine = groups.Where(g => subjects.TryGetValue(g, out var owner) && ReferenceEquals(owner, auditEvent)).ToList();
                if (mine.Count == 0)
                {
                    continue;
                }
                var kinds = mine.Select(g => g.Kind).Distinct().ToList();
                var subject = mine.Count == 1
                    ? (mine[0].Name.Length == 0 ? mine[0].Kind : mine[0].Kind + ": " + mine[0].Name)
                    : (kinds.Count == 1 ? kinds[0] + ": " + mine.Count.ToString(CultureInfo.InvariantCulture) + " changed" : string.Join(", ", kinds));
                auditEvent.Subject = subject.Length > 300 ? subject.Substring(0, 300) : subject;
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            // Structured changes are an addition to the audit text; the audited save must go through.
        }
    }

    private sealed class ChangeGroup
    {
        public string Name { get; set; } = "";
        /// <summary>"User", "Approval rule", ...: with Name the subject of the audit event.</summary>
        public string Kind { get; set; } = "";
        public Guid? ContractId { get; set; }
        public List<FieldChangeDto> Changes { get; } = new();
    }

    private static async Task<List<ChangeGroup>> CollectAsync(DbContext context, IAppDbContext db, CancellationToken cancellationToken)
    {
        var entries = context.ChangeTracker.Entries()
            .Where(e => e.State == EntityState.Added || e.State == EntityState.Modified || e.State == EntityState.Deleted)
            .ToList();
        var ruled = entries.Where(e => Rules.ContainsKey(e.Entity.GetType())).ToList();
        var departmentLinks = entries.Where(e => e.Entity is UserDepartment).ToList();
        var entityLinks = entries.Where(e => e.Entity is UserEntityManagement).ToList();
        var tagLinks = entries.Where(e => e.Entity is ContractTag).ToList();
        var groups = new List<ChangeGroup>();
        if (ruled.Count == 0 && departmentLinks.Count == 0 && entityLinks.Count == 0 && tagLinks.Count == 0)
        {
            return groups;
        }
        var names = await LoadNamesAsync(context, db, cancellationToken);

        foreach (var entry in ruled)
        {
            var rule = Rules[entry.Entity.GetType()];
            var group = new ChangeGroup { Name = SafeName(rule, entry.Entity, names), Kind = rule.Label, ContractId = rule.ContractIdOf?.Invoke(entry.Entity) };
            var contractCurrency = entry.Entity is Contract contractRow ? contractRow.Currency : null;
            foreach (var property in entry.Properties)
            {
                var propertyName = property.Metadata.Name;
                if (AlwaysHidden.Contains(propertyName) || rule.Hidden.Contains(propertyName))
                {
                    continue;
                }
                rule.Properties.TryGetValue(propertyName, out var propertyRule);
                var kind = propertyRule?.Kind ?? ValueKind.Plain;
                if (kind != ValueKind.Json && kind != ValueKind.File && LooksSecret(propertyName))
                {
                    // A column that holds a credential or a rendered message body is never written
                    // to the audit trail, whatever rule (or no rule) it has: the value is masked, and a
                    // change from one masked value to another is left out.
                    kind = ValueKind.Secret;
                }
                var label = propertyRule?.Label ?? TemplateCatalog.LabelFor(propertyName);
                var field = propertyRule?.Key ?? FieldKey(propertyName);
                object? before = entry.State == EntityState.Added ? null : property.OriginalValue;
                object? after = entry.State == EntityState.Deleted ? null : property.CurrentValue;
                if (entry.State == EntityState.Modified && SameValue(before, after))
                {
                    continue;
                }
                if (kind == ValueKind.Json)
                {
                    AddJsonChanges(group.Changes, field, label, before as string, after as string, names);
                    continue;
                }
                (string?, string) none = (null, AuditFormat.TypeText);
                var from = entry.State == EntityState.Added ? none : Format(before, kind, names);
                var to = entry.State == EntityState.Deleted ? none : Format(after, kind, names);
                if (from.Item1 == to.Item1)
                {
                    continue;
                }
                var change = new FieldChangeDto
                {
                    Field = field,
                    Label = label,
                    Old = from.Item1 ?? "",
                    New = to.Item1 ?? "",
                    Type = entry.State == EntityState.Deleted ? from.Item2 : to.Item2
                };
                if (kind == ValueKind.MoneyDkk)
                {
                    change.Currency = "DKK";
                }
                else if (kind == ValueKind.ContractMoney)
                {
                    change.Currency = contractCurrency;
                }
                group.Changes.Add(change);
            }
            if (group.Changes.Count > 0)
            {
                groups.Add(group);
            }
        }

        // Memberships are rows of their own; they are reported as one list per user.
        await AddMembershipChangesAsync(groups, db, names, departmentLinks, true, cancellationToken);
        await AddMembershipChangesAsync(groups, db, names, entityLinks, false, cancellationToken);
        await AddTagChangesAsync(groups, db, names, tagLinks, cancellationToken);
        return groups;
    }

    private static string SafeName(EntityRule rule, object row, Names names)
    {
        try
        {
            return rule.Name(row, names) ?? "";
        }
        catch (Exception)
        {
            return "";
        }
    }

    private static async Task AddMembershipChangesAsync(
        List<ChangeGroup> groups, IAppDbContext db, Names names, List<EntityEntry> links, bool departments, CancellationToken cancellationToken)
    {
        if (links.Count == 0)
        {
            return;
        }
        Guid UserOf(object row) => departments ? ((UserDepartment)row).UserId : ((UserEntityManagement)row).UserId;
        Guid TargetOf(object row) => departments ? ((UserDepartment)row).DepartmentId : ((UserEntityManagement)row).EntityId;
        bool HeadOf(object row) => departments && ((UserDepartment)row).IsHead;

        foreach (var userGroup in links.GroupBy(l => UserOf(l.Entity)))
        {
            var userId = userGroup.Key;
            // The stored list (before this save) as target id -> head flag.
            var before = new Dictionary<Guid, bool>();
            if (departments)
            {
                foreach (var row in await db.UserDepartments.AsNoTracking().Where(d => d.UserId == userId).ToListAsync(cancellationToken))
                {
                    before[row.DepartmentId] = row.IsHead;
                }
            }
            else
            {
                foreach (var row in await db.UserEntityManagements.AsNoTracking().Where(m => m.UserId == userId).ToListAsync(cancellationToken))
                {
                    before[row.EntityId] = false;
                }
            }
            var after = new Dictionary<Guid, bool>(before);
            foreach (var link in userGroup.Where(l => l.State == EntityState.Deleted))
            {
                after.Remove(TargetOf(link.Entity));
            }
            foreach (var link in userGroup.Where(l => l.State == EntityState.Added || l.State == EntityState.Modified))
            {
                after[TargetOf(link.Entity)] = HeadOf(link.Entity);
            }
            string? Text(Dictionary<Guid, bool> set)
            {
                if (set.Count == 0)
                {
                    return null;
                }
                var parts = set
                    .Select(p => (departments ? names.Department(p.Key) : names.Entity(p.Key)) + (p.Value ? " (head)" : ""))
                    .OrderBy(p => p, StringComparer.OrdinalIgnoreCase);
                return string.Join("; ", parts);
            }
            var from = Text(before);
            var to = Text(after);
            if (from == to)
            {
                continue;
            }
            var userName = names.User(userId);
            var group = groups.FirstOrDefault(g => g.Name == userName && g.Kind == "User");
            if (group is null)
            {
                group = new ChangeGroup { Name = userName, Kind = "User" };
                groups.Add(group);
            }
            group.Changes.Add(new FieldChangeDto
            {
                Field = departments ? "departments" : "managedEntities",
                Label = departments ? "Departments" : "Entity management",
                Old = AuditFormat.Shorten(from) ?? "",
                New = AuditFormat.Shorten(to) ?? "",
                Type = AuditFormat.TypeList
            });
        }
    }

    /// <summary>Tags of a contract as one list change (field "tags").</summary>
    private static async Task AddTagChangesAsync(List<ChangeGroup> groups, IAppDbContext db, Names names, List<EntityEntry> links, CancellationToken cancellationToken)
    {
        if (links.Count == 0)
        {
            return;
        }
        foreach (var tag in await db.Tags.AsNoTracking().Select(t => new { t.Id, t.Name }).ToListAsync(cancellationToken))
        {
            names.Tags[tag.Id] = tag.Name;
        }
        foreach (var contractGroup in links.GroupBy(l => ((ContractTag)l.Entity).ContractId))
        {
            var contractId = contractGroup.Key;
            var before = await db.ContractTags.AsNoTracking().Where(t => t.ContractId == contractId).Select(t => t.TagId).ToListAsync(cancellationToken);
            var after = new List<Guid>(before);
            foreach (var link in contractGroup.Where(l => l.State == EntityState.Deleted))
            {
                after.Remove(((ContractTag)link.Entity).TagId);
            }
            foreach (var link in contractGroup.Where(l => l.State == EntityState.Added))
            {
                var tagId = ((ContractTag)link.Entity).TagId;
                if (!after.Contains(tagId))
                {
                    after.Add(tagId);
                }
            }
            var from = AuditFormat.JoinList(before.Select(names.Tag).OrderBy(n => n, StringComparer.OrdinalIgnoreCase));
            var to = AuditFormat.JoinList(after.Select(names.Tag).OrderBy(n => n, StringComparer.OrdinalIgnoreCase));
            if (from == to)
            {
                continue;
            }
            var group = groups.FirstOrDefault(g => g.ContractId == contractId && g.Kind == "Contract");
            if (group is null)
            {
                group = new ChangeGroup { Kind = "Contract", ContractId = contractId };
                groups.Add(group);
            }
            group.Changes.Add(new FieldChangeDto
            {
                Field = "tags", Label = "Tags", Old = AuditFormat.Shorten(from) ?? "", New = AuditFormat.Shorten(to) ?? "", Type = AuditFormat.TypeList
            });
        }
    }

    private static async Task<Names> LoadNamesAsync(DbContext context, IAppDbContext db, CancellationToken cancellationToken)
    {
        var names = new Names();
        foreach (var row in await db.Users.AsNoTracking().Select(u => new { u.Id, u.Name }).ToListAsync(cancellationToken))
        {
            names.Users[row.Id] = row.Name;
        }
        foreach (var row in await db.LegalEntities.AsNoTracking().Select(e => new { e.Id, e.Name }).ToListAsync(cancellationToken))
        {
            names.Entities[row.Id] = row.Name;
        }
        foreach (var row in await db.Departments.AsNoTracking().Select(d => new { d.Id, d.Name }).ToListAsync(cancellationToken))
        {
            names.Departments[row.Id] = row.Name;
        }
        foreach (var row in await db.ContractTypes.AsNoTracking().Select(t => new { t.Id, t.Name }).ToListAsync(cancellationToken))
        {
            names.Types[row.Id] = row.Name;
        }
        foreach (var row in await db.TemplateCategories.AsNoTracking().Select(c => new { c.Id, c.Name }).ToListAsync(cancellationToken))
        {
            names.Categories[row.Id] = row.Name;
        }
        // Linked contracts are named by number and title; only looked up when a link is in this save.
        var linkedIds = context.ChangeTracker.Entries<ContractLink>().Select(e => e.Entity.ToId).Distinct().ToList();
        if (linkedIds.Count > 0)
        {
            foreach (var row in await db.Contracts.AsNoTracking().Where(c => linkedIds.Contains(c.Id)).Select(c => new { c.Id, c.ContractNo, c.Title }).ToListAsync(cancellationToken))
            {
                names.Contracts[row.Id] = row.ContractNo + " " + row.Title;
            }
        }
        // Rows created in this very save are not in the database yet.
        foreach (var entry in context.ChangeTracker.Entries().Where(e => e.State == EntityState.Added || e.State == EntityState.Modified))
        {
            switch (entry.Entity)
            {
                case AppUser user: names.Users[user.Id] = user.Name; break;
                case LegalEntity entity: names.Entities[entity.Id] = entity.Name; break;
                case Department department: names.Departments[department.Id] = department.Name; break;
                case ContractType type: names.Types[type.Id] = type.Name; break;
                case TemplateCategory category: names.Categories[category.Id] = category.Name; break;
            }
        }
        return names;
    }

    private static bool SameValue(object? before, object? after)
    {
        if (before is null || after is null)
        {
            return before is null && after is null;
        }
        if (before is byte[] left && after is byte[] right)
        {
            return ReferenceEquals(left, right) || left.AsSpan().SequenceEqual(right);
        }
        return before.Equals(after);
    }

    /// <summary>"SignatureEntityIdsJson" -> "signatureEntityIds"; "IsActive" -> "isActive".</summary>
    private static string FieldKey(string propertyName)
    {
        var name = propertyName.EndsWith("Json", StringComparison.Ordinal) && propertyName.Length > 4
            ? propertyName.Substring(0, propertyName.Length - 4)
            : propertyName;
        return name.Length == 0 ? name : char.ToLowerInvariant(name[0]) + name.Substring(1);
    }

    private static (string?, string) Format(object? value, ValueKind kind, Names names)
    {
        string? text;
        string type;
        switch (kind)
        {
            case ValueKind.User:
                text = value is Guid userId ? names.User(userId) : null;
                type = AuditFormat.TypeRef;
                break;
            case ValueKind.Entity:
                text = value is Guid entityId ? names.Entity(entityId) : null;
                type = AuditFormat.TypeRef;
                break;
            case ValueKind.Department:
                text = value is Guid departmentId ? names.Department(departmentId) : null;
                type = AuditFormat.TypeRef;
                break;
            case ValueKind.ContractType:
                text = value is Guid typeId ? names.Type(typeId) : null;
                type = AuditFormat.TypeRef;
                break;
            case ValueKind.Category:
                text = value is Guid categoryId ? names.Category(categoryId) : null;
                type = AuditFormat.TypeRef;
                break;
            case ValueKind.UserList:
                text = AuditFormat.JoinList(NotificationRouting.SplitIds(value as string).Select(names.User));
                type = AuditFormat.TypeList;
                break;
            case ValueKind.EntityListJson:
                text = AuditFormat.JoinList(JsonDefaults.ReadList<Guid>(value as string).Select(names.Entity));
                type = AuditFormat.TypeList;
                break;
            case ValueKind.TypeListJson:
                text = AuditFormat.JoinList(JsonDefaults.ReadList<Guid>(value as string).Select(names.Type));
                type = AuditFormat.TypeList;
                break;
            case ValueKind.DepartmentListJson:
                text = AuditFormat.JoinList(JsonDefaults.ReadList<Guid>(value as string).Select(names.Department));
                type = AuditFormat.TypeList;
                break;
            case ValueKind.TextListJson:
                text = AuditFormat.JoinList(JsonDefaults.ReadList<string>(value as string));
                type = AuditFormat.TypeList;
                break;
            case ValueKind.TextList:
                text = AuditFormat.JoinList(NotificationRouting.SplitList(value as string));
                type = AuditFormat.TypeList;
                break;
            case ValueKind.Channels:
                // Teams is no longer offered (release 5); stored values may still name it.
                text = AuditFormat.JoinList(NotificationRouting.SplitList(value as string).Where(c => c != "Teams"));
                type = AuditFormat.TypeList;
                break;
            case ValueKind.Roles:
                text = value is AppRole roles ? AuditFormat.JoinList(roles.ToNames()) : null;
                type = AuditFormat.TypeList;
                break;
            case ValueKind.Stages:
                text = StagesText(value as string, names);
                type = AuditFormat.TypeText;
                break;
            case ValueKind.MoneyDkk:
                text = value is decimal amount ? AuditFormat.Number(amount) : null;
                type = AuditFormat.TypeMoney;
                break;
            case ValueKind.ContractMoney:
                text = value is decimal contractAmount ? AuditFormat.Number(contractAmount) : null;
                type = AuditFormat.TypeMoney;
                break;
            case ValueKind.ContractRef:
                text = value is Guid contractRef ? names.Contract(contractRef) : null;
                type = AuditFormat.TypeRef;
                break;
            case ValueKind.Secret:
                text = value is null || (value is string secret && secret.Length == 0) ? null : AuditFormat.Secret;
                type = AuditFormat.TypeText;
                break;
            default:
                var scalar = AuditFormat.Scalar(value);
                text = scalar.Text;
                type = scalar.Type;
                break;
        }
        return (AuditFormat.Shorten(text), type);
    }

    /// <summary>"Stage 1: Department head, Mette Holm; Stage 2: Group CFO".</summary>
    private static string? StagesText(string? json, Names names)
    {
        var stages = JsonDefaults.ReadList<ApprovalStageDefinition>(json).OrderBy(s => s.Order).ToList();
        if (stages.Count == 0)
        {
            return null;
        }
        var parts = new List<string>();
        foreach (var stage in stages)
        {
            var approvers = (stage.Approvers ?? new List<ApproverDefinition>())
                .Select(a => a.Kind == ApproverKind.User ? (a.UserId is null ? "Unknown user" : names.User(a.UserId.Value)) : ApproverDirectory.Label(a.Kind));
            parts.Add("Stage " + stage.Order.ToString(CultureInfo.InvariantCulture) + ": " + string.Join(", ", approvers));
        }
        return string.Join("; ", parts);
    }

    // ---------- settings documents (JSON columns) ----------

    private static void AddJsonChanges(List<FieldChangeDto> changes, string field, string label, string? before, string? after, Names names)
    {
        var from = Flatten(before, names);
        var to = Flatten(after, names);
        if (from is null || to is null)
        {
            // Not a JSON document (the digest default is a plain word): compare as text.
            var oldText = AuditFormat.Shorten(string.IsNullOrWhiteSpace(before) ? null : before);
            var newText = AuditFormat.Shorten(string.IsNullOrWhiteSpace(after) ? null : after);
            if (oldText != newText)
            {
                changes.Add(new FieldChangeDto { Field = field, Label = label, Old = oldText ?? "", New = newText ?? "", Type = AuditFormat.TypeText });
            }
            return;
        }
        foreach (var path in from.Keys.Union(to.Keys).OrderBy(k => k, StringComparer.Ordinal).ToList())
        {
            from.TryGetValue(path, out var oldValue);
            to.TryGetValue(path, out var newValue);
            if (oldValue == newValue)
            {
                continue;
            }
            var pathLabel = string.Join(" / ", path.Split('.').Select(TemplateCatalog.LabelFor).Where(p => p.Length > 0));
            changes.Add(new FieldChangeDto
            {
                Field = path,
                Label = pathLabel.Length == 0 ? label : pathLabel,
                Old = AuditFormat.Shorten(oldValue) ?? "",
                New = AuditFormat.Shorten(newValue) ?? "",
                Type = JsonType(oldValue ?? newValue)
            });
        }
    }

    private static string JsonType(string? value)
    {
        if (value == "true" || value == "false") return AuditFormat.TypeBool;
        if (value is not null && value.Contains("; ", StringComparison.Ordinal)) return AuditFormat.TypeList;
        return AuditFormat.TypeText;
    }

    /// <summary>A JSON document as path -> display value; null when the text is not a JSON object or array.</summary>
    private static Dictionary<string, string?>? Flatten(string? json, Names names)
    {
        var result = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(json))
        {
            return result;
        }
        var trimmed = json.TrimStart();
        if (!trimmed.StartsWith("{", StringComparison.Ordinal) && !trimmed.StartsWith("[", StringComparison.Ordinal))
        {
            return null;
        }
        try
        {
            using var document = JsonDocument.Parse(json);
            Walk(document.RootElement, "", result, names, 0);
            return result;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static void Walk(JsonElement element, string path, Dictionary<string, string?> result, Names names, int depth)
    {
        if (depth > 6 || result.Count > 400)
        {
            return;
        }
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    Walk(property.Value, path.Length == 0 ? property.Name : path + "." + property.Name, result, names, depth + 1);
                }
                break;
            case JsonValueKind.Array:
                var items = element.EnumerateArray().ToList();
                if (items.All(i => i.ValueKind != JsonValueKind.Object && i.ValueKind != JsonValueKind.Array))
                {
                    var parts = items.Select(i => Leaf(i, names, path)).Where(p => p is not null).Select(p => p!).ToList();
                    result[path.Length == 0 ? "value" : path] = parts.Count == 0 ? null : string.Join("; ", parts);
                }
                else
                {
                    for (var i = 0; i < items.Count; i++)
                    {
                        Walk(items[i], (path.Length == 0 ? "item" : path) + "." + (i + 1).ToString(CultureInfo.InvariantCulture), result, names, depth + 1);
                    }
                }
                break;
            default:
                result[path.Length == 0 ? "value" : path] = Leaf(element, names, path);
                break;
        }
    }

    private static readonly string[] SecretMarkers =
    {
        "secret", "password", "passwd", "pwd", "apikey", "api_key", "accesscode", "access_code", "token",
        "connectionstring", "connection_string", "credential", "privatekey", "private_key", "signingkey",
        "clientkey", "sharedkey", "accesskey", "certificate", "html"
    };

    /// <summary>
    /// Whether a property name or a path inside a settings document names a credential (access code,
    /// secret, token, password, key, connection string) or a raw HTML body. Such values are replaced
    /// by a mask; an unchanged mask on both sides means no change is recorded at all.
    /// </summary>
    private static bool LooksSecret(string path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return false;
        }
        var lower = path.ToLowerInvariant();
        foreach (var marker in SecretMarkers)
        {
            if (lower.Contains(marker, StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    private static string? Leaf(JsonElement element, Names names, string path = "")
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.True: return "true";
            case JsonValueKind.False: return "false";
            case JsonValueKind.Number:
                return element.TryGetDecimal(out var number) ? AuditFormat.Number(number) : element.GetRawText();
            case JsonValueKind.String:
                var text = element.GetString();
                if (string.IsNullOrWhiteSpace(text))
                {
                    return null;
                }
                if (LooksSecret(path))
                {
                    return AuditFormat.Secret;
                }
                if (text.Length == 36 && Guid.TryParse(text, out var id))
                {
                    return names.Any(id) ?? text;
                }
                return text;
            default:
                return null;
        }
    }
}
