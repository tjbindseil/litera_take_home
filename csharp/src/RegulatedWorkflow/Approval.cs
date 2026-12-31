namespace RegulatedWorkflow;

/// <summary>An approval covers exactly one requester, tenant, action and vendor.</summary>
public sealed record ApprovalScope(string TenantId, ActionType Action, string VendorId, string RequestedBy);

public sealed record ApprovalCheck(bool Approved, string ApprovalRequestId);

public sealed class ApprovalStore
{
    private static readonly Role[] ApproverRoles = [Role.ComplianceOfficer];

    private sealed class ApprovalRequest(ApprovalScope scope)
    {
        public string Id { get; } = Guid.NewGuid().ToString();
        public ApprovalScope Scope { get; } = scope;
        public string? ApprovedBy { get; set; }
        public bool Consumed { get; set; }
    }

    // Requests run on many threads, so checking and consuming an approval must be one step.
    private readonly Lock _lock = new();
    private readonly List<ApprovalRequest> _requests = [];

    /// <summary>
    /// Verifies the approvedBy claim against a recorded approval, or opens a request.
    /// A successful check uses the approval.
    /// </summary>
    public ApprovalCheck RequestOrVerifyApproval(ApprovalScope scope, string? claimedApprover)
    {
        lock (_lock)
        {
            var request = _requests.Find(r => !r.Consumed && r.Scope == scope);
            if (request is null)
            {
                request = new ApprovalRequest(scope);
                _requests.Add(request);
            }
            var approved = request.ApprovedBy is not null && request.ApprovedBy == claimedApprover;
            if (approved) request.Consumed = true;
            return new ApprovalCheck(approved, request.Id);
        }
    }

    /// <summary>The human step. In production this is a separate, authenticated endpoint.</summary>
    public bool RecordApproval(IAuditSink sink, string approvalRequestId, string tenantId, string userId, Role role)
    {
        lock (_lock)
        {
            var request = _requests.Find(r => r.Id == approvalRequestId && r.Scope.TenantId == tenantId);
            var allowed =
                request is not null &&
                request.ApprovedBy is null &&
                ApproverRoles.Contains(role) &&
                request.Scope.RequestedBy != userId; // no self-approval

            // Audit first: if this write throws, the approval is not recorded.
            sink.Write(new AuditEvent
            {
                Type = allowed ? AuditEventType.ApprovalRecorded : AuditEventType.ApprovalRefused,
                CorrelationId = approvalRequestId,
                TenantId = tenantId,
                UserId = userId,
                VendorId = request?.Scope.VendorId,
                Action = request is null ? null : request.Scope.Action,
            });
            if (allowed) request!.ApprovedBy = userId;
            return allowed;
        }
    }
}
