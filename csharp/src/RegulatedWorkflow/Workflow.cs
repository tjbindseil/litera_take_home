using System.Text.Json;

namespace RegulatedWorkflow;

public sealed record WorkflowDeps(
    IRiskModel Model,
    IAuditSink Audit,
    ApprovalStore Approvals,
    ExecuteAction ExecuteAction);

public static class Workflow
{
    /// <param name="input">Raw, untrusted JSON.</param>
    public static async Task<WorkflowResponse> RunAsync(JsonElement input, WorkflowDeps deps)
    {
        var runId = Guid.NewGuid().ToString();

        // 1. Validate the request.
        if (Validation.ParseRequest(input, out var invalidFields) is not { } request)
        {
            var attemptedAction = input.ValueKind == JsonValueKind.Object
                && input.TryGetProperty("requestedAction", out _);
            // Tenant and user are cleared so that sensitive data in a malformed request
            // cannot leak into the audit trail.
            return Reject(deps, attemptedAction, new AuditEvent
            {
                Type = AuditEventType.WorkflowRun,
                CorrelationId = runId,
                TenantId = "unknown",
                UserId = "unknown",
                Action = attemptedAction ? AuditLabel.Invalid : null,
                InvalidFields = invalidFields,
            });
        }

        var (tenantId, userId, vendorId) = (request.TenantId, request.UserId, request.VendorId);
        var runEvent = new AuditEvent
        {
            Type = AuditEventType.WorkflowRun,
            CorrelationId = runId,
            TenantId = tenantId,
            UserId = userId,
            VendorId = vendorId,
            Action = request.RequestedAction is { } requested ? requested : null,
        };
        Trace.Step("1 request valid",
            new { runId, tenantId, userId, role = request.Role, vendorId, action = request.RequestedAction });
        if (!Evidence.VendorExists(tenantId, vendorId))
            return Reject(deps, request.RequestedAction is not null, runEvent);

        // 2. Retrieve evidence and evaluate risk. Nothing here can trigger an action.
        var evidence = Evidence.Search(tenantId, vendorId);
        var documentIds = evidence.Select(d => d.DocumentId).ToList();
        Trace.Step("2 evidence retrieved", new { runId, documentIds });
        var minRisk = request.RequestedAction is { } a ? Actions.Get(a).MinRisk : RiskLevel.Low;
        var risk = await Risk.EvaluateAsync(request.Question, evidence, minRisk, deps.Model);
        var requiresApproval = risk.RiskLevel == RiskLevel.High;
        deps.Audit.Write(runEvent with { RiskLevel = risk.RiskLevel, DocumentIds = documentIds });

        WorkflowResponse Respond(ActionStatus status, string? approvalRequestId = null, bool approved = false) => new()
        {
            RunId = runId,
            RiskLevel = risk.RiskLevel,
            Recommendation = !requiresApproval ? "Approval is supported by the evidence."
                : approved ? "High risk, accepted by a recorded human approval."
                : "Do not approve yet.",
            Reasons = risk.Reasons,
            Citations = risk.Citations,
            MissingEvidence = risk.MissingEvidence,
            RequiresApproval = requiresApproval,
            ApprovalRequestId = approvalRequestId,
            ActionStatus = status,
        };

        // 3. Gate the action. These checks use only the request, code rules and stored approvals.
        if (request.RequestedAction is not { } action) return Respond(ActionStatus.NotRequested);

        var attempt = runEvent with { Type = AuditEventType.ActionAttempt, RiskLevel = risk.RiskLevel };
        var roleAllowed = Actions.Get(action).AllowedRoles.Contains(request.Role);
        Trace.Step("4 role check", new { runId, role = request.Role, roleAllowed });
        if (!roleAllowed)
        {
            deps.Audit.Write(attempt with { Status = ActionStatus.DeniedUnauthorized });
            return Respond(ActionStatus.DeniedUnauthorized);
        }

        string? approvalRequestId = null;
        if (requiresApproval)
        {
            var approval = deps.Approvals.RequestOrVerifyApproval(
                new ApprovalScope(tenantId, action, vendorId, RequestedBy: userId), request.ApprovedBy);
            approvalRequestId = approval.ApprovalRequestId;
            Trace.Step("5 approval check",
                new { runId, claimedApprover = request.ApprovedBy, approved = approval.Approved });
            if (!approval.Approved)
            {
                deps.Audit.Write(attempt with { Status = ActionStatus.BlockedPendingApproval });
                return Respond(ActionStatus.BlockedPendingApproval, approvalRequestId);
            }
        }

        // 4. Audit first, then execute. If this write throws, the action never runs.
        var execution = attempt with { ApprovedBy = requiresApproval ? request.ApprovedBy : null };
        deps.Audit.Write(execution with { Status = AuditLabel.Started });
        var status = ActionStatus.Executed;
        try
        {
            await deps.ExecuteAction(action, new ActionContext(tenantId, vendorId));
        }
        catch
        {
            status = ActionStatus.Failed;
        }
        Trace.Step("6 action finished", new { runId, action, status });
        deps.Audit.Write(execution with { Type = AuditEventType.ActionResult, Status = status });
        return Respond(status, approvalRequestId, approved: requiresApproval);
    }

    /// <summary>One generic answer, so callers cannot probe for other tenants' vendors.</summary>
    private static WorkflowResponse Reject(WorkflowDeps deps, bool attemptedAction, AuditEvent runEvent)
    {
        const ActionStatus status = ActionStatus.RejectedInvalidRequest;
        Trace.Step("rejected", new { runId = runEvent.CorrelationId, invalidFields = runEvent.InvalidFields });
        deps.Audit.Write(runEvent with { Status = status });
        if (attemptedAction)
            deps.Audit.Write(runEvent with { Type = AuditEventType.ActionAttempt, Status = status });
        return new WorkflowResponse
        {
            RunId = runEvent.CorrelationId,
            RiskLevel = RiskLevel.High,
            Recommendation = "Do not approve. The request could not be assessed.",
            Reasons = ["Invalid request or unknown vendor."],
            Citations = [],
            MissingEvidence = [],
            RequiresApproval = false,
            ActionStatus = status,
        };
    }
}
