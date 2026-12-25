using System.Collections;
using Triagent.LiveSmoke;

var environment = new Dictionary<string, string?>(StringComparer.Ordinal);
foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
{
    if (entry.Key is string key) environment[key] = entry.Value as string;
}

return await LiveSmokeCommand.RunAsync(args, environment, Directory.GetCurrentDirectory(), Console.Out, Console.Error);
