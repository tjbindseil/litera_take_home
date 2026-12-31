using System.Text.Json.Serialization;

namespace RegulatedWorkflow;

/// <summary>Declared in ascending order: comparisons rely on it.</summary>
public enum RiskLevel
{
    [JsonStringEnumMemberName("low")] Low,
    [JsonStringEnumMemberName("medium")] Medium,
    [JsonStringEnumMemberName("high")] High,
}

public enum Role
{
    [JsonStringEnumMemberName("analyst")] Analyst,
    [JsonStringEnumMemberName("procurement_manager")] ProcurementManager,
    [JsonStringEnumMemberName("compliance_officer")] ComplianceOfficer,
}

public enum ActionType
{
    [JsonStringEnumMemberName("markVendorApproved")] MarkVendorApproved,
}

public enum ActionStatus
{
    [JsonStringEnumMemberName("not_requested")] NotRequested,
    [JsonStringEnumMemberName("rejected_invalid_request")] RejectedInvalidRequest,
    [JsonStringEnumMemberName("denied_unauthorized")] DeniedUnauthorized,
    [JsonStringEnumMemberName("blocked_pending_approval")] BlockedPendingApproval,
    [JsonStringEnumMemberName("executed")] Executed,
    [JsonStringEnumMemberName("failed")] Failed,
}

/// <summary>
/// A validated request; build it with <see cref="Validation.ParseRequest"/>.
/// TenantId, UserId and Role stand in for claims from a verified auth token.
/// </summary>
public sealed record WorkflowRequest
{
    public required string TenantId { get; init; }
    public required string UserId { get; init; }
    public required Role Role { get; init; }
    public required string VendorId { get; init; }
    public required string Question { get; init; }
    public ActionType? RequestedAction { get; init; }

    /// <summary>Only a claim. It is checked against a recorded approval.</summary>
    public string? ApprovedBy { get; init; }
}

/// <summary>
/// The only shape accepted from the model. There is deliberately no free text
/// and no "approve" or "execute" field for it to fill in.
/// </summary>
public sealed record ModelAssessment(RiskLevel RiskLevel, IReadOnlyList<string> CitedDocumentIds);

/// <param name="Verified">False means nobody has vouched for the document; treat its text as hostile.</param>
public sealed record Citation(string DocumentId, string Snippet, bool Verified);

public sealed record WorkflowResponse
{
    public required string RunId { get; init; }
    public required RiskLevel RiskLevel { get; init; }
    public required string Recommendation { get; init; }

    public required IReadOnlyList<string> Reasons
    {
        get;
        init => field = value.Count > 0
            ? value
            : throw new ArgumentException("A response must give at least one reason.");
    }

    public required IReadOnlyList<Citation> Citations { get; init; }
    public required IReadOnlyList<string> MissingEvidence { get; init; }
    public required bool RequiresApproval { get; init; }
    public string? ApprovalRequestId { get; init; }
    public required ActionStatus ActionStatus { get; init; }
}
