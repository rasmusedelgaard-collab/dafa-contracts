using Dafa.Contracts.Core.Abstractions;

namespace Dafa.Contracts.Core.Dtos;

// Manage > Data control (December 2026), administrators only.

/// <summary>A field that is compared with the DAFA standard: one column of the page.</summary>
public class DataControlFieldDto
{
    /// <summary>A key of <c>StandardFields</c>, or "cf." + the key of a custom field.</summary>
    public string Key { get; set; } = "";
    public string Label { get; set; } = "";
    /// <summary>An active rule covers the field, for at least some documents.</summary>
    public bool HasRule { get; set; }
}

public class DataControlItemDto : ContractListItemDto
{
    /// <summary>The registered values by field, as shown. Null = the field does not apply to the document.</summary>
    public Dictionary<string, string?> Values { get; set; } = new();
    /// <summary>The registered values compared with the rules as they are now.</summary>
    public List<Deviation> Deviations { get; set; } = new();
    /// <summary>The result kept at submission. Null for a draft and for documents that were not compared at submission.</summary>
    public List<Deviation>? AtSubmission { get; set; }
}

/// <summary>Documents per result, within the filters but regardless of the chosen result.</summary>
public class DataControlCountsDto
{
    public int All { get; set; }
    public int Outside { get; set; }
    public int Open { get; set; }
    public int Within { get; set; }
    public int Missing { get; set; }
}

public class DataControlDto : PagedDto<DataControlItemDto>
{
    public List<DataControlFieldDto> Fields { get; set; } = new();
    public DataControlCountsDto Counts { get; set; } = new();
}
