using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.Extensions.Configuration;

namespace Pinula.Admin.Services;

public sealed class ComfyUiException(string message) : Exception(message);

public sealed class ComfyUiClient(HttpClient http, IConfiguration configuration)
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan MaxDuration = TimeSpan.FromMinutes(5);

    public async Task<string> WriteTextAsync(string instructions, string message, CancellationToken ct)
    {
        JsonObject workflow = await LoadWorkflowAsync("ComfyUi:PromptWorkflow", ct);
        JsonNode inputs = GetInputs(workflow, "TextGenerateV2");
        inputs["system_prompt"] = instructions;
        inputs["prompt"] = message;
        inputs["sampling_mode.seed"] = CreateSeed();

        JsonNode text = await RunAsync(workflow, "text", ct);
        return ((string)text!).Trim();
    }

    public async Task<byte[]> GenerateImageAsync(string prompt, CancellationToken ct)
    {
        JsonObject workflow = await LoadWorkflowAsync("ComfyUi:ImageWorkflow", ct);
        GetInputs(workflow, "CLIPTextEncode")["text"] = prompt;
        GetInputs(workflow, "KSampler")["seed"] = CreateSeed();

        JsonNode image = await RunAsync(workflow, "images", ct);

        string url = $"view?filename={Uri.EscapeDataString((string)image["filename"]!)}"
                     + $"&subfolder={Uri.EscapeDataString((string)image["subfolder"]!)}"
                     + $"&type={image["type"]}&preview=jpeg;92";
        return await http.GetByteArrayAsync(url, ct);
    }

    private static long CreateSeed() => Random.Shared.NextInt64(1L << 48);

    private async Task<JsonObject> LoadWorkflowAsync(string setting, CancellationToken ct)
    {
        string file = configuration[setting] ?? throw new ComfyUiException($"{setting} is missing in appsettings.json.");
        string json = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, file), ct);
        return JsonNode.Parse(json)!.AsObject();
    }

    private static JsonNode GetInputs(JsonObject workflow, string nodeType)
    {
        List<JsonNode> nodes = workflow
            .Select(node => node.Value!)
            .Where(node => (string?)node["class_type"] == nodeType)
            .ToList();

        return nodes.Count == 1
            ? nodes[0]["inputs"]!
            : throw new ComfyUiException($"The workflow must have exactly one {nodeType} node.");
    }

    private async Task<JsonNode> RunAsync(JsonObject workflow, string outputName, CancellationToken ct)
    {
        string promptId = await QueueAsync(workflow, ct);
        JsonNode result = await WaitForResultAsync(promptId, ct);

        return result["outputs"]?.AsObject()
                   .SelectMany(output => output.Value?[outputName]?.AsArray() ?? [])
                   .FirstOrDefault()
               ?? throw new ComfyUiException($"ComfyUI failed: {DescribeFailure(result)}");
    }

    private async Task<string> QueueAsync(JsonObject workflow, CancellationToken ct)
    {
        using HttpResponseMessage response = await http.PostAsJsonAsync("prompt", new JsonObject { ["prompt"] = workflow }, ct);

        if (response.StatusCode == HttpStatusCode.BadRequest)
        {
            JsonNode? body = await response.Content.ReadFromJsonAsync<JsonNode>(ct);
            throw new ComfyUiException($"ComfyUI refused the workflow: {DescribeRefusal(body)}");
        }

        response.EnsureSuccessStatusCode();
        JsonNode? result = await response.Content.ReadFromJsonAsync<JsonNode>(ct);
        return (string)result!["prompt_id"]!;
    }

    private static string DescribeRefusal(JsonNode? body)
    {
        JsonNode? nodeError = (body?["node_errors"] as JsonObject)?
            .SelectMany(node => node.Value?["errors"]?.AsArray() ?? [])
            .FirstOrDefault();

        return (string?)nodeError?["details"] ?? (string?)body?["error"]?["message"] ?? "unknown error";
    }

    private async Task<JsonNode> WaitForResultAsync(string promptId, CancellationToken ct)
    {
        DateTime deadline = DateTime.UtcNow + MaxDuration;

        while (DateTime.UtcNow < deadline)
        {
            JsonNode? history = await http.GetFromJsonAsync<JsonNode>($"history/{promptId}", ct);

            if (history?[promptId] is { } result) return result;

            await Task.Delay(PollInterval, ct);
        }

        throw new ComfyUiException("ComfyUI did not finish in time.");
    }

    private static string DescribeFailure(JsonNode result)
    {
        JsonNode? error = result["status"]?["messages"]?.AsArray()
            .FirstOrDefault(message => (string?)message?[0] == "execution_error");

        return ((string?)error?[1]?["exception_message"])?.Trim() ?? "nothing was returned";
    }
}
