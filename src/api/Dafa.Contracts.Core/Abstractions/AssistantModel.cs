namespace Dafa.Contracts.Core.Abstractions;

/// <summary>
/// AI assistant (December 2026): the language model behind the chat panel. The model never reads
/// the database: it can only ask for the read-only functions in <see cref="AssistantModelRequest.Tools"/>,
/// which the app runs as the signed-in user through the access filter.
/// Implementations: RuleBasedAssistantModel (test mode, no external calls) and
/// AzureOpenAiAssistantModel (production, Assistant:Provider=AzureOpenAI).
/// </summary>
public interface IAssistantModel
{
    /// <summary>"Rules" (test mode) or "AzureOpenAI".</summary>
    string Name { get; }

    Task<AssistantModelReply> CompleteAsync(AssistantModelRequest request, CancellationToken cancellationToken = default);
}

public sealed class AssistantModelRequest
{
    public string SystemPrompt { get; set; } = "";
    public List<AssistantModelMessage> Messages { get; set; } = new();
    public List<AssistantToolSpec> Tools { get; set; } = new();
    /// <summary>Today in the app's calendar, so the model can resolve "next quarter" and the like.</summary>
    public DateOnly Today { get; set; }
}

/// <summary>One message of the conversation the model sees. Role: user, assistant or tool.</summary>
public sealed class AssistantModelMessage
{
    public string Role { get; set; } = "user";
    public string Content { get; set; } = "";
    /// <summary>Role assistant: the functions the model asked for in this turn.</summary>
    public List<AssistantToolCall> ToolCalls { get; set; } = new();
    /// <summary>Role tool: the call this is the result of.</summary>
    public string? ToolCallId { get; set; }
    /// <summary>Role tool: a short plain-language digest of the result (the test-mode model answers from it).</summary>
    public string? Digest { get; set; }
}

public sealed class AssistantToolCall
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>The arguments as a JSON object.</summary>
    public string ArgumentsJson { get; set; } = "{}";
}

public sealed class AssistantToolSpec
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    /// <summary>JSON schema of the arguments object.</summary>
    public string ParametersJson { get; set; } = "{\"type\":\"object\",\"properties\":{}}";
}

/// <summary>Either a final answer (Text) or functions to run first (ToolCalls).</summary>
public sealed class AssistantModelReply
{
    public string? Text { get; set; }
    public List<AssistantToolCall> ToolCalls { get; set; } = new();
}
