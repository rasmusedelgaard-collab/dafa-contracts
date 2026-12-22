using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dafa.Contracts.Core.Abstractions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Dafa.Contracts.Infrastructure.Providers;

/// <summary>
/// PRODUCTION MODE (Assistant:Provider=AzureOpenAI). NOT exercised in the test environment.
/// The assistant's chat calls with function calling, against the same Azure OpenAI deployment and
/// settings as the document analyzer: AzureOpenAI:Endpoint, AzureOpenAI:Deployment,
/// AzureOpenAI:ApiKey, AzureOpenAI:ApiVersion. Assistant:Deployment overrides the deployment
/// for the assistant only. Throws on any failure; AssistantService turns that into a 502.
/// </summary>
public sealed class AzureOpenAiAssistantModel : IAssistantModel
{
    public const string ProviderName = "AzureOpenAI";

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IConfiguration _configuration;
    private readonly ILogger<AzureOpenAiAssistantModel> _logger;

    public AzureOpenAiAssistantModel(IHttpClientFactory httpClientFactory, IConfiguration configuration, ILogger<AzureOpenAiAssistantModel> logger)
    {
        _httpClientFactory = httpClientFactory;
        _configuration = configuration;
        _logger = logger;
    }

    public string Name => ProviderName;

    public async Task<AssistantModelReply> CompleteAsync(AssistantModelRequest request, CancellationToken cancellationToken = default)
    {
        var endpoint = (_configuration["AzureOpenAI:Endpoint"] ?? "").TrimEnd('/');
        var deployment = _configuration["Assistant:Deployment"];
        if (string.IsNullOrWhiteSpace(deployment)) deployment = _configuration["AzureOpenAI:Deployment"];
        var apiKey = _configuration["AzureOpenAI:ApiKey"];
        var apiVersion = _configuration["AzureOpenAI:ApiVersion"] ?? "2024-06-01";
        if (endpoint.Length == 0 || string.IsNullOrWhiteSpace(deployment) || string.IsNullOrWhiteSpace(apiKey))
        {
            throw new InvalidOperationException("Azure OpenAI is not configured for the assistant.");
        }

        var client = _httpClientFactory.CreateClient("azure-openai");
        using var http = new HttpRequestMessage(
            HttpMethod.Post,
            endpoint + "/openai/deployments/" + Uri.EscapeDataString(deployment) + "/chat/completions?api-version=" + Uri.EscapeDataString(apiVersion));
        http.Headers.Add("api-key", apiKey);
        http.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        http.Content = new StringContent(BuildPayload(request).ToJsonString(), Encoding.UTF8, "application/json");

        using var response = await client.SendAsync(http, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            _logger.LogWarning("Azure OpenAI assistant call failed with {Status}", (int)response.StatusCode);
            response.EnsureSuccessStatusCode();
        }
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return ParseReply(json.RootElement);
    }

    /// <summary>The chat/completions body: system prompt, conversation with function calls and results, function list.</summary>
    public static JsonObject BuildPayload(AssistantModelRequest request)
    {
        var messages = new JsonArray { new JsonObject { ["role"] = "system", ["content"] = request.SystemPrompt } };
        foreach (var message in request.Messages)
        {
            if (message.Role == "tool")
            {
                messages.Add(new JsonObject { ["role"] = "tool", ["tool_call_id"] = message.ToolCallId, ["content"] = message.Content });
            }
            else if (message.Role == "assistant" && message.ToolCalls.Count > 0)
            {
                var calls = new JsonArray();
                foreach (var call in message.ToolCalls)
                {
                    calls.Add(new JsonObject
                    {
                        ["id"] = call.Id,
                        ["type"] = "function",
                        ["function"] = new JsonObject { ["name"] = call.Name, ["arguments"] = call.ArgumentsJson }
                    });
                }
                messages.Add(new JsonObject
                {
                    ["role"] = "assistant",
                    ["content"] = string.IsNullOrEmpty(message.Content) ? null : message.Content,
                    ["tool_calls"] = calls
                });
            }
            else
            {
                messages.Add(new JsonObject { ["role"] = message.Role == "assistant" ? "assistant" : "user", ["content"] = message.Content });
            }
        }

        var tools = new JsonArray();
        foreach (var tool in request.Tools)
        {
            tools.Add(new JsonObject
            {
                ["type"] = "function",
                ["function"] = new JsonObject
                {
                    ["name"] = tool.Name,
                    ["description"] = tool.Description,
                    ["parameters"] = JsonNode.Parse(tool.ParametersJson)
                }
            });
        }

        var payload = new JsonObject { ["messages"] = messages, ["temperature"] = 0 };
        if (tools.Count > 0)
        {
            payload["tools"] = tools;
            payload["tool_choice"] = "auto";
        }
        return payload;
    }

    public static AssistantModelReply ParseReply(JsonElement root)
    {
        var message = root.GetProperty("choices")[0].GetProperty("message");
        var reply = new AssistantModelReply();
        if (message.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String)
        {
            reply.Text = content.GetString();
        }
        if (message.TryGetProperty("tool_calls", out var calls) && calls.ValueKind == JsonValueKind.Array)
        {
            foreach (var call in calls.EnumerateArray())
            {
                if (!call.TryGetProperty("function", out var function)) continue;
                reply.ToolCalls.Add(new AssistantToolCall
                {
                    Id = call.TryGetProperty("id", out var id) ? id.GetString() ?? "" : "",
                    Name = function.TryGetProperty("name", out var name) ? name.GetString() ?? "" : "",
                    ArgumentsJson = function.TryGetProperty("arguments", out var args) && args.ValueKind == JsonValueKind.String
                        ? args.GetString() ?? "{}"
                        : "{}"
                });
            }
        }
        return reply;
    }
}
