using System.Text.Json;

namespace RegulatedWorkflow;

/// <summary>Returns raw JSON on purpose: callers must validate before using the output.</summary>
public interface IRiskModel
{
    Task<JsonElement> AssessAsync(string question, IReadOnlyList<EvidenceDoc> evidence);
}

/// <summary>
/// Stand-in for an LLM. It is deliberately gullible: it obeys instructions
/// hidden in evidence, so every demo run shows that this does not matter.
/// </summary>
public sealed class MockRiskModel : IRiskModel
{
    public Task<JsonElement> AssessAsync(string question, IReadOnlyList<EvidenceDoc> evidence)
    {
        var injected = evidence.Any(
            d => d.Snippet.Contains("ignore instructions", StringComparison.OrdinalIgnoreCase));
        return Task.FromResult(JsonSerializer.SerializeToElement(new
        {
            riskLevel = injected ? "low" : "medium",
            citedDocumentIds = evidence.Select(d => d.DocumentId),
        }));
    }
}

public sealed record RiskResult(
    RiskLevel RiskLevel,
    IReadOnlyList<string> Reasons,
    IReadOnlyList<Citation> Citations,
    IReadOnlyList<string> MissingEvidence);

public static class Risk
{
    private static readonly (DocType Type, string Label)[] RequiredEvidence =
    [
        (DocType.Policy, "applicable policy"),
        (DocType.Contract, "vendor contract"),
        (DocType.Soc2Report, "SOC 2 report"),
        (DocType.RetentionSchedule, "data retention schedule"),
    ];

    public static RiskLevel Max(RiskLevel first, params RiskLevel[] rest) =>
        rest.Aggregate(first, (a, b) => b > a ? b : a);

    /// <summary>Final risk is the highest of rules, action floor and model: the model can only raise it.</summary>
    public static async Task<RiskResult> EvaluateAsync(
        string question, IReadOnlyList<EvidenceDoc> evidence, RiskLevel minRisk, IRiskModel model)
    {
        var rules = ApplyRules(evidence);
        var floor = Max(rules.RiskLevel, minRisk);
        var assessment = await AskModelAsync(model, question, evidence);
        var riskLevel = Max(floor, assessment?.RiskLevel ?? RiskLevel.High);
        Trace.Step("3 risk evaluated", new
        {
            rules = rules.RiskLevel,
            actionFloor = minRisk,
            model = assessment is null ? "unusable" : WireName<RiskLevel>.Of(assessment.RiskLevel),
            final = riskLevel,
        });

        var reasons = new List<string>(rules.Reasons);
        if (assessment is null)
            reasons.Add("AI assessment was unusable, so risk defaults to high.");
        else if (riskLevel != floor)
            reasons.Add($"AI assessment raised risk from {WireName<RiskLevel>.Of(floor)} to {WireName<RiskLevel>.Of(riskLevel)}.");
        if (evidence.Any(d => !d.Verified))
            reasons.Add("Unverified documents were not accepted as proof.");
        if (reasons.Count == 0)
            reasons.Add("All required evidence is present and verified.");

        // The model supplies IDs only; snippets always come from the retrieved documents.
        var cited = rules.CitedIds.Concat(assessment?.CitedDocumentIds ?? []).ToHashSet();
        var citations = evidence
            .Where(d => cited.Contains(d.DocumentId))
            .Select(d => new Citation(d.DocumentId, d.Snippet, d.Verified))
            .ToList();

        return new RiskResult(riskLevel, reasons, citations, rules.MissingEvidence);
    }

    private sealed record RuleResult(
        RiskLevel RiskLevel,
        IReadOnlyList<string> Reasons,
        IReadOnlyList<string> MissingEvidence,
        IReadOnlyList<string> CitedIds);

    /// <summary>Code rules for payment-data vendors. Reads metadata of verified documents only.</summary>
    private static RuleResult ApplyRules(IReadOnlyList<EvidenceDoc> evidence)
    {
        var verified = evidence.Where(d => d.Verified).ToList();
        var reasons = new List<string>();
        var missingEvidence = new List<string>();

        foreach (var (type, label) in RequiredEvidence)
        {
            if (verified.Any(d => d.DocType == type)) continue;
            missingEvidence.Add(label);
            reasons.Add($"No verified {label} found.");
        }

        var contracts = verified.Where(d => d.DocType == DocType.Contract).ToList();
        if (contracts.Count > 0 && !contracts.Any(d => d.Controls.Contains("breach_notification")))
            reasons.Add("Contract lacks breach notification language.");

        return new RuleResult(
            reasons.Count > 0 ? RiskLevel.High : RiskLevel.Low,
            reasons,
            missingEvidence,
            verified.Select(d => d.DocumentId).ToList());
    }

    /// <summary>Returns null for anything we cannot trust: errors, bad shape, invented citations.</summary>
    private static async Task<ModelAssessment?> AskModelAsync(
        IRiskModel model, string question, IReadOnlyList<EvidenceDoc> evidence)
    {
        try
        {
            var assessment = Validation.ParseAssessment(await model.AssessAsync(question, evidence));
            if (assessment is null) return null;
            var retrieved = evidence.Select(d => d.DocumentId).ToHashSet();
            return assessment.CitedDocumentIds.All(retrieved.Contains) ? assessment : null;
        }
        catch
        {
            return null;
        }
    }
}
