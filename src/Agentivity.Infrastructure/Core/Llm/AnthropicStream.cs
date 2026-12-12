using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Agentivity.Infrastructure.Core.Llm;

/// <summary>
/// Anthropic's Messages API answered as a stream (<c>"stream": true</c>), put back together as the one message it would have
/// answered at once, so that nothing else changes. Streamed, a long answer is never cut by a fixed time while it is still being
/// written (a turn of the Assistant rewriting a dozen steps of a big workflow took more than ten minutes, and was lost at the
/// tenth): only a stream that says nothing for <see cref="Silence"/> is given up. Anthropic says "ping" while it thinks.
/// </summary>
internal static class AnthropicStream
{
    /// <summary>How long the stream may say nothing before it is given up.</summary>
    internal static TimeSpan Silence { get; set; } = TimeSpan.FromMinutes(3);

    /// <summary>The longest Anthropic may take to start answering; once it does, only silence gives it up.</summary>
    internal static readonly TimeSpan Longest = TimeSpan.FromMinutes(60);

    /// <summary>Whether a request goes to Anthropic's Messages API, to be streamed.</summary>
    internal static bool Applies(LlmWireRequest request) =>
        string.Equals(request.Provider, "Anthropic", StringComparison.Ordinal) && request.Path == "/v1/messages" && !request.Body.ContainsKey("stream");

    /// <summary>
    /// The message the stream tells, as Anthropic would have answered it at once (<c>{"type":"message","content":[…],"usage":…}</c>),
    /// or the error it ended on (<c>{"type":"error","error":…}</c>). Throws <see cref="TimeoutException"/> when it goes silent.
    /// </summary>
    internal static async Task<string> ReadAsync(Stream body, CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(body, Encoding.UTF8);
        JsonObject message = new() { ["type"] = "message", ["role"] = "assistant", ["content"] = new JsonArray() };
        var blocks = new SortedDictionary<int, JsonObject>();
        var texts = new Dictionary<int, StringBuilder>();
        var data = new StringBuilder();

        while (true)
        {
            string? line;
            using (var silent = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                silent.CancelAfter(Silence);
                try
                {
                    line = await reader.ReadLineAsync(silent.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    throw new TimeoutException($"Anthropic said nothing for {Silence.TotalMinutes:0} minutes in the middle of its answer.");
                }
            }

            if (line is null)
                break;

            if (line.StartsWith("data:", StringComparison.Ordinal))
            {
                data.Append(line.AsSpan(5).TrimStart());
                continue;
            }

            if (line.Length > 0 || data.Length == 0)
                continue;

            // A blank line: the event is whole.
            var json = data.ToString();
            data.Clear();
            if (JsonNode.Parse(json) is not JsonObject e)
                continue;

            switch (e["type"]?.GetValue<string>())
            {
                case "message_start" when e["message"] is JsonObject start:
                    foreach (var (name, value) in start)
                    {
                        if (name != "content")
                            message[name] = value?.DeepClone();
                    }

                    break;
                case "content_block_start" when e["content_block"] is JsonObject block:
                    var at = e["index"]?.GetValue<int>() ?? blocks.Count;
                    blocks[at] = (JsonObject)block.DeepClone();
                    texts[at] = new StringBuilder();
                    break;
                case "content_block_delta" when e["delta"] is JsonObject delta:
                    var index = e["index"]?.GetValue<int>() ?? 0;
                    if (!texts.TryGetValue(index, out var text))
                        texts[index] = text = new StringBuilder();
                    switch (delta["type"]?.GetValue<string>())
                    {
                        case "text_delta":
                            text.Append(delta["text"]?.GetValue<string>());
                            break;
                        case "input_json_delta":
                            text.Append(delta["partial_json"]?.GetValue<string>());
                            break;
                        case "thinking_delta":
                            text.Append(delta["thinking"]?.GetValue<string>());
                            break;
                        case "signature_delta" when blocks.TryGetValue(index, out var signed):
                            signed["signature"] = delta["signature"]?.GetValue<string>();
                            break;
                    }

                    break;
                case "message_delta":
                    if (e["delta"] is JsonObject ending)
                    {
                        foreach (var (name, value) in ending)
                            message[name] = value?.DeepClone();
                    }

                    if (e["usage"] is JsonObject more)
                    {
                        var usage = message["usage"] as JsonObject ?? [];
                        foreach (var (name, value) in more)
                            usage[name] = value?.DeepClone();
                        message["usage"] = usage;
                    }

                    break;
                case "error":
                    // The answer ends on an error: told as Anthropic tells one.
                    return json;
            }
        }

        var content = new JsonArray();
        foreach (var (index, block) in blocks)
        {
            var written = texts.TryGetValue(index, out var text) ? text.ToString() : "";
            switch (block["type"]?.GetValue<string>())
            {
                case "text":
                    block["text"] = written;
                    break;
                case "tool_use":
                case "server_tool_use":
                    try
                    {
                        block["input"] = written.Length == 0 ? block["input"]?.DeepClone() ?? new JsonObject() : JsonNode.Parse(written);
                    }
                    catch (JsonException)
                    {
                        // Arguments that are not JSON are handed on as they came: whoever reads them says so.
                        block["input"] = written;
                    }
                    break;
                case "thinking":
                    block["thinking"] = written;
                    break;
            }

            content.Add(block);
        }

        message["content"] = content;
        return message.ToJsonString();
    }
}
