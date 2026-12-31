using System.Text.Json;
using System.Text.RegularExpressions;

namespace RegulatedWorkflow;

/// <summary>Strict parsing of untrusted JSON. Unknown fields, wrong types and explicit nulls are refused.</summary>
public static partial class Validation
{
    /// <summary>In Unicode code points, not UTF-16 units, so an emoji counts once.</summary>
    private const int MaxQuestionLength = 2000;
    private const int MaxCitedDocuments = 20;

    // The narrow format keeps free text out of IDs, which are written to the audit log.
    // \z, not $: in .NET, $ also matches before a trailing newline.
    [GeneratedRegex(@"\A[a-z0-9-]{1,64}\z")]
    private static partial Regex IdPattern();

    /// <summary>
    /// Returns null when invalid. invalidFields then holds field names, never values;
    /// "request" stands for the request as a whole, including unknown fields.
    /// </summary>
    public static WorkflowRequest? ParseRequest(JsonElement input, out IReadOnlyList<string> invalidFields)
    {
        if (input.ValueKind != JsonValueKind.Object)
        {
            invalidFields = ["request"];
            return null;
        }

        var invalid = new List<string>();
        var known = new HashSet<string>(StringComparer.Ordinal);

        string? Text(string name, Func<string, bool> isValid, bool optional = false)
        {
            known.Add(name);
            if (!input.TryGetProperty(name, out var element))
            {
                if (!optional) invalid.Add(name);
                return null;
            }
            var value = AsString(element);
            if (value is not null && isValid(value)) return value;
            invalid.Add(name);
            return null;
        }

        var tenantId = Text("tenantId", IdPattern().IsMatch);
        var userId = Text("userId", IdPattern().IsMatch);
        var role = WireName<Role>.Parse(Text("role", v => WireName<Role>.Parse(v) is not null));
        var vendorId = Text("vendorId", IdPattern().IsMatch);
        var question = Text("question", v => v.EnumerateRunes().Count() is >= 1 and <= MaxQuestionLength);
        var action = WireName<ActionType>.Parse(
            Text("requestedAction", v => WireName<ActionType>.Parse(v) is not null, optional: true));
        var approvedBy = Text("approvedBy", IdPattern().IsMatch, optional: true);
        if (!HasOnly(input, known)) invalid.Add("request");

        invalidFields = invalid;
        if (invalid.Count > 0) return null;
        return new WorkflowRequest
        {
            TenantId = tenantId!,
            UserId = userId!,
            Role = role!.Value,
            VendorId = vendorId!,
            Question = question!,
            RequestedAction = action,
            ApprovedBy = approvedBy,
        };
    }

    /// <summary>Returns null when invalid.</summary>
    public static ModelAssessment? ParseAssessment(JsonElement output)
    {
        if (output.ValueKind != JsonValueKind.Object
            || !HasOnly(output, new HashSet<string> { "riskLevel", "citedDocumentIds" })
            || !output.TryGetProperty("riskLevel", out var risk)
            || !output.TryGetProperty("citedDocumentIds", out var cited)
            || WireName<RiskLevel>.Parse(AsString(risk)) is not { } riskLevel
            || cited.ValueKind != JsonValueKind.Array
            || cited.GetArrayLength() > MaxCitedDocuments)
            return null;

        var ids = new List<string>();
        foreach (var element in cited.EnumerateArray())
        {
            if (AsString(element) is not { } id) return null;
            ids.Add(id);
        }
        return new ModelAssessment(riskLevel, ids);
    }

    private static string? AsString(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.String) return null;
        try
        {
            return element.GetString();
        }
        catch (InvalidOperationException)
        {
            return null; // valid JSON, but not valid Unicode, such as a lone "\ud800"
        }
    }

    private static bool HasOnly(JsonElement element, HashSet<string> known)
    {
        try
        {
            return element.EnumerateObject().All(p => known.Contains(p.Name));
        }
        catch (InvalidOperationException)
        {
            return false; // a property name that is not valid Unicode
        }
    }
}
