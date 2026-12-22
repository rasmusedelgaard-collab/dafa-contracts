namespace Dafa.Contracts.Core.Dtos;

// AI assistant (December 2026), phase 1: questions on register data. See docs/DECISIONS.md.

/// <summary>POST assistant/ask: the conversation so far, oldest first; the last message is the new question.</summary>
public class AssistantAskInput
{
    public List<AssistantChatMessageDto> Messages { get; set; } = new();
}

public class AssistantChatMessageDto
{
    /// <summary>user or assistant.</summary>
    public string Role { get; set; } = "user";
    public string Content { get; set; } = "";
}

public class AssistantAnswerDto
{
    public string Answer { get; set; } = "";
    /// <summary>The contracts the answer is based on, each one the caller can open.</summary>
    public List<AssistantCitationDto> Citations { get; set; } = new();
    /// <summary>Questions the caller has left today; null when there is no limit.</summary>
    public int? RemainingToday { get; set; }
    /// <summary>Rules (test mode) or AzureOpenAI.</summary>
    public string Provider { get; set; } = "";
}

public class AssistantCitationDto
{
    public Guid ContractId { get; set; }
    public string ContractNo { get; set; } = "";
    public string Title { get; set; } = "";
    public string Counterparty { get; set; } = "";
}

/// <summary>GET assistant/status: whether the panel is shown to the caller.</summary>
public class AssistantStatusDto
{
    public bool Enabled { get; set; }
    /// <summary>The caller's roles include one the assistant is turned on for.</summary>
    public bool Allowed { get; set; }
    public int DailyQuestionLimit { get; set; }
    public int? RemainingToday { get; set; }
    public string Provider { get; set; } = "";
}

/// <summary>GET/PUT admin/assistant-settings (AppSettings key "assistant").</summary>
public class AssistantSettingsDto
{
    public bool Enabled { get; set; } = true;
    /// <summary>Questions per user per day (UTC); 0 = no limit.</summary>
    public int DailyQuestionLimit { get; set; } = 50;
    /// <summary>Roles that get the assistant: Reader, ContractOwner, Approver, Admin.</summary>
    public List<string> Roles { get; set; } = new() { "Reader", "ContractOwner", "Approver", "Admin" };
}
