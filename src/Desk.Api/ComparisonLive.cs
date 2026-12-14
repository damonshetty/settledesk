using System.ClientModel;
using Azure.AI.OpenAI;
using Desk.Core;
using Microsoft.Extensions.AI;
using OllamaSharp;

namespace Desk.Api;

/// <summary>
/// Builds live clients for the model comparison. Nothing is built unless the matching opt-in is set,
/// so settings used by the drafter alone never cause a comparison call.
/// </summary>
public static class ComparisonLive
{
    public static ComparisonLiveSources FromEnvironment(IConfiguration configuration, Func<string, string?>? readEnv = null)
    {
        readEnv ??= Environment.GetEnvironmentVariable;
        IChatClient? azure = null;
        var azureWhy = "live Azure OpenAI is off (COMPARISON_LIVE_AZURE is not 1), so no hosted call is made.";
        if (IsOn(readEnv("COMPARISON_LIVE_AZURE")))
        {
            var endpoint = configuration["Diagnosis:AzureOpenAI:Endpoint"];
            var deployment = configuration["Diagnosis:AzureOpenAI:Deployment"];
            var apiKey = configuration["Diagnosis:AzureOpenAI:ApiKey"];
            if (string.IsNullOrWhiteSpace(endpoint) || string.IsNullOrWhiteSpace(deployment) || string.IsNullOrWhiteSpace(apiKey))
            {
                azureWhy = "Azure OpenAI is enabled for live mode but the endpoint, deployment or key is missing.";
            }
            else if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri))
            {
                azureWhy = "Diagnosis:AzureOpenAI:Endpoint is not a valid URL.";
            }
            else
            {
                azure = new AzureOpenAIClient(uri, new ApiKeyCredential(apiKey)).GetChatClient(deployment).AsIChatClient();
                azureWhy = "";
            }
        }

        IChatClient? local = null;
        var localWhy = "no local model endpoint is configured (set COMPARISON_LIVE_LOCAL=1 and Diagnosis__Ollama__Endpoint).";
        if (IsOn(readEnv("COMPARISON_LIVE_LOCAL")))
        {
            var endpoint = configuration["Diagnosis:Ollama:Endpoint"];
            var model = configuration["Diagnosis:Ollama:Model"] ?? "llama3.2";
            if (!string.IsNullOrWhiteSpace(endpoint) && Uri.TryCreate(endpoint, UriKind.Absolute, out var uri))
            {
                local = new OllamaApiClient(uri, model);
                localWhy = "";
            }
            else
            {
                localWhy = "COMPARISON_LIVE_LOCAL is 1 but Diagnosis:Ollama:Endpoint is missing or not a valid URL.";
            }
        }

        return new ComparisonLiveSources
        {
            AzureClient = azure,
            AzureUnavailable = azureWhy,
            LocalClient = local,
            LocalUnavailable = localWhy
        };
    }

    private static bool IsOn(string? value) => value == "1" || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
}
