using System.ClientModel;
using OpenAI;
using OpenAI.Chat;

// Point the official OpenAI SDK at TokenGate by changing only the endpoint and key.
var baseUrl = Environment.GetEnvironmentVariable("TOKENGATE_BASE_URL") ?? "http://localhost:8080/v1";
var apiKey = Environment.GetEnvironmentVariable("TOKENGATE_API_KEY") ?? "tg_live_dev_only_change_me";
var model = Environment.GetEnvironmentVariable("TOKENGATE_MODEL") ?? "tg-auto";

var client = new OpenAIClient(
    new ApiKeyCredential(apiKey),
    new OpenAIClientOptions { Endpoint = new Uri(baseUrl) });

var chat = client.GetChatClient(model);

Console.WriteLine($"Endpoint: {baseUrl}");
Console.WriteLine($"Model:    {model}");
Console.WriteLine();

var completion = await chat.CompleteChatAsync(
    [
        new SystemChatMessage("You are a concise assistant."),
        new UserChatMessage("In one sentence, what does an LLM gateway do?")
    ]);

var message = completion.Value;
Console.WriteLine("Non-streaming:");
Console.WriteLine(message.Content[0].Text);
Console.WriteLine($"Usage: {message.Usage.InputTokenCount} in / {message.Usage.OutputTokenCount} out");
Console.WriteLine();

Console.WriteLine("Streaming:");
await foreach (var update in chat.CompleteChatStreamingAsync(
    [new UserChatMessage("Count from one to five.")]))
{
    foreach (var part in update.ContentUpdate)
    {
        Console.Write(part.Text);
    }
}

Console.WriteLine();
