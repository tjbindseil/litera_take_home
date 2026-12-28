import { randomUUID } from "node:crypto";
import { ACTIONS, executeMockAction, type ExecuteAction } from "./actions.js";
import { ApprovalStore } from "./approval.js";
import { InMemoryAuditSink, writeAuditEvent, type AuditSink } from "./audit.js";
import { searchEvidence, vendorExists } from "./evidence.js";
import { evaluateRisk, mockRiskModel, type RiskModel } from "./risk.js";
import { trace } from "./trace.js";
import { WorkflowRequest, WorkflowResponse, type ActionStatus } from "./types.js";

export interface WorkflowDeps {
  model: RiskModel;
  audit: AuditSink;
  approvals: ApprovalStore;
  executeAction: ExecuteAction;
}

export function createDeps() {
  return {
    model: mockRiskModel,
    audit: new InMemoryAuditSink(),
    approvals: new ApprovalStore(),
    executeAction: executeMockAction,
  };
}

export async function runWorkflow(input: unknown, deps: WorkflowDeps): Promise<WorkflowResponse> {
  const runId = randomUUID();

  // 1. Validate the request.
  const parsed = WorkflowRequest.safeParse(input);
  if (!parsed.success) {
    const attemptedAction =
      typeof input === "object" &&
      input !== null &&
      "requestedAction" in input &&
      input.requestedAction !== undefined;
    // Code Review Note: don't want sensitive data to leak into the audit trail, if the request is malformed, clear tenant and user
    return reject(deps, attemptedAction, {
      correlationId: runId,
      tenantId: "unknown",
      userId: "unknown",
      action: attemptedAction ? "invalid" : undefined,
      invalidFields: [...new Set(parsed.error.issues.map((i) => String(i.path[0] ?? "request")))],
    });
  }
  const {
    tenantId,
    userId,
    role,
    vendorId,
    question,
    requestedAction: action,
    approvedBy,
  } = parsed.data;
  const auditBase = { correlationId: runId, tenantId, userId, vendorId, action };
  trace("1 request valid", { runId, tenantId, userId, role, vendorId, action });
  if (!vendorExists(tenantId, vendorId)) return reject(deps, action !== undefined, auditBase);

  // 2. Retrieve evidence and evaluate risk. Nothing here can trigger an action.
  const evidence = searchEvidence(tenantId, vendorId);
  trace("2 evidence retrieved", { runId, documentIds: evidence.map((d) => d.documentId) });
  const risk = await evaluateRisk({
    question,
    evidence,
    minRisk: action ? ACTIONS[action].minRisk : "low",
    model: deps.model,
  });
  const requiresApproval = risk.riskLevel === "high";
  writeAuditEvent(deps.audit, {
    ...auditBase,
    type: "workflow_run",
    riskLevel: risk.riskLevel,
    documentIds: evidence.map((d) => d.documentId),
  });

  const respond = (
    actionStatus: ActionStatus,
    extra: { approvalRequestId?: string; approved?: boolean } = {},
  ): WorkflowResponse =>
    WorkflowResponse.parse({
      runId,
      ...risk,
      recommendation: !requiresApproval
        ? "Approval is supported by the evidence."
        : extra.approved
          ? "High risk, accepted by a recorded human approval."
          : "Do not approve yet.",
      requiresApproval,
      approvalRequestId: extra.approvalRequestId,
      actionStatus,
    });

  // 3. Gate the action. These checks use only the request, code rules and stored approvals.
  // code review - I guess there's only one action for now? (`markVendorApproved`)
  if (!action) return respond("not_requested");

  const attempt = { ...auditBase, type: "action_attempt" as const, riskLevel: risk.riskLevel };
  const roleAllowed = ACTIONS[action].allowedRoles.includes(role);
  trace("4 role check", { runId, role, roleAllowed });
  if (!roleAllowed) {
    writeAuditEvent(deps.audit, { ...attempt, status: "denied_unauthorized" });
    return respond("denied_unauthorized");
  }

  let approvalRequestId: string | undefined;
  if (requiresApproval) {
    const approval = deps.approvals.requestOrVerifyApproval(
      { tenantId, action, vendorId, requestedBy: userId },
      approvedBy,
    );
    approvalRequestId = approval.approvalRequestId;
    trace("5 approval check", { runId, claimedApprover: approvedBy, approved: approval.approved });
    if (!approval.approved) {
      writeAuditEvent(deps.audit, { ...attempt, status: "blocked_pending_approval" });
      return respond("blocked_pending_approval", { approvalRequestId });
    }
  }

  // 4. Audit first, then execute. If this write throws, the action never runs.
  const verifiedApprover = requiresApproval ? approvedBy : undefined;
  writeAuditEvent(deps.audit, { ...attempt, status: "started", approvedBy: verifiedApprover });
  let status: "executed" | "failed" = "executed";
  try {
    await deps.executeAction(action, { tenantId, vendorId });
  } catch {
    status = "failed";
  }
  trace("6 action finished", { runId, action, status });
  writeAuditEvent(deps.audit, {
    ...attempt,
    type: "action_result",
    status,
    approvedBy: verifiedApprover,
  });
  return respond(status, { approvalRequestId, approved: requiresApproval });
}

/** One generic answer, so callers cannot probe for other tenants' vendors. */
function reject(
  deps: WorkflowDeps,
  attemptedAction: boolean,
  event: Omit<Parameters<typeof writeAuditEvent>[1], "type" | "status">,
): WorkflowResponse {
  const status = "rejected_invalid_request" as const;
  trace("rejected", { runId: event.correlationId, invalidFields: event.invalidFields });
  writeAuditEvent(deps.audit, { ...event, type: "workflow_run", status });
  if (attemptedAction) writeAuditEvent(deps.audit, { ...event, type: "action_attempt", status });
  return WorkflowResponse.parse({
    runId: event.correlationId,
    riskLevel: "high",
    recommendation: "Do not approve. The request could not be assessed.",
    reasons: ["Invalid request or unknown vendor."],
    citations: [],
    missingEvidence: [],
    requiresApproval: false,
    actionStatus: status,
  });
}
