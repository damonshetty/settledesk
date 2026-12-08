using Azure.AI.OpenAI;
using Desk.Core;
using Microsoft.Extensions.AI;
using OllamaSharp;
using System.ClientModel;

namespace Desk.Api;

public static class ChatClientFactory
{
    public static IChatClient Create(IConfiguration configuration)
    {
        var provider = (configuration["Diagnosis:Provider"] ?? "local").Trim().ToLowerInvariant();
        return provider switch
        {
            "" or "local" => new LocalGroundedChatClient(),
            "azure-openai" => CreateAzure(configuration),
            "ollama" => CreateOllama(configuration),
            _ => throw new InvalidOperationException(
                $"Unknown Diagnosis:Provider '{provider}'. Use local, azure-openai, or ollama.")
        };
    }

    private static IChatClient CreateAzure(IConfiguration configuration)
    {
        var endpoint = configuration["Diagnosis:AzureOpenAI:Endpoint"];
        var deployment = configuration["Diagnosis:AzureOpenAI:Deployment"];
        var apiKey = configuration["Diagnosis:AzureOpenAI:ApiKey"];
        if (string.IsNullOrWhiteSpace(endpoint) || string.IsNullOrWhiteSpace(deployment) || string.IsNullOrWhiteSpace(apiKey))
        {
            throw new InvalidOperationException(
                "The azure-openai provider needs Diagnosis:AzureOpenAI:Endpoint, Diagnosis:AzureOpenAI:Deployment, and Diagnosis:AzureOpenAI:ApiKey from the environment. Do not commit the key.");
        }
        var azure = new AzureOpenAIClient(new Uri(endpoint), new ApiKeyCredential(apiKey));
        return azure.GetChatClient(deployment).AsIChatClient();
    }

    private static IChatClient CreateOllama(IConfiguration configuration)
    {
        var endpoint = configuration["Diagnosis:Ollama:Endpoint"];
        if (string.IsNullOrWhiteSpace(endpoint))
        {
            endpoint = "http://localhost:11434";
        }
        var model = configuration["Diagnosis:Ollama:Model"];
        if (string.IsNullOrWhiteSpace(model))
        {
            model = "llama3.2";
        }
        return new OllamaApiClient(new Uri(endpoint), model);
    }
}
