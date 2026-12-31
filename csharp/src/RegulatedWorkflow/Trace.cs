using System.Text.Json;

namespace RegulatedWorkflow;

/// <summary>
/// Developer tracing, off unless TRACE=1. Goes to stderr so stdout stays clean.
/// Same rule as the audit log: IDs and statuses only, never question or evidence text.
/// </summary>
public static class Trace
{
    public static void Step(string step, object details)
    {
        if (Environment.GetEnvironmentVariable("TRACE") == "1")
            Console.Error.WriteLine($"[trace] {step} {JsonSerializer.Serialize(details, Json.Compact)}");
    }
}
