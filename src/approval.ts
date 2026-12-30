import { randomUUID } from "node:crypto";
import { writeAuditEvent, type AuditSink } from "./audit.js";
import type { ActionType, Role } from "./types.js";

const APPROVER_ROLES: Role[] = ["compliance_officer"];

/** An approval covers exactly one requester, tenant, action and vendor. */
interface ApprovalScope {
  tenantId: string;
  action: ActionType;
  vendorId: string;
  requestedBy: string;
}
interface ApprovalRequest extends ApprovalScope {
  id: string;
  approvedBy?: string;
  consumed?: boolean;
}

export class ApprovalStore {
  private readonly requests: ApprovalRequest[] = [];

  /** Verifies the approvedBy claim against a recorded approval, or opens a request.
   * a successful check uses the approval */
  requestOrVerifyApproval(scope: ApprovalScope, claimedApprover?: string) {
    let request = this.requests.find(
      (r) =>
        (r.consumed === undefined || !r.consumed) &&
        r.tenantId === scope.tenantId &&
        r.action === scope.action &&
        r.vendorId === scope.vendorId &&
        r.requestedBy === scope.requestedBy,
    );
    if (!request) {
      request = { ...scope, id: randomUUID() };
      this.requests.push(request);
    }
    const approved = request.approvedBy !== undefined && request.approvedBy === claimedApprover;
    if (approved) {
      request.consumed = true;
    }
    return { approved, approvalRequestId: request.id };
  }

  /** The human step. In production this is a separate, authenticated endpoint. */
  recordApproval(
    sink: AuditSink,
    input: { approvalRequestId: string; tenantId: string; userId: string; role: Role },
  ): boolean {
    const request = this.requests.find(
      (r) => r.id === input.approvalRequestId && r.tenantId === input.tenantId,
    );
    const allowed =
      request !== undefined &&
      request.approvedBy === undefined &&
      APPROVER_ROLES.includes(input.role) &&
      request.requestedBy !== input.userId; // no self-approval

    writeAuditEvent(sink, {
      type: allowed ? "approval_recorded" : "approval_refused",
      correlationId: input.approvalRequestId,
      tenantId: input.tenantId,
      userId: input.userId,
      vendorId: request?.vendorId,
      action: request?.action,
    });
    if (allowed) request.approvedBy = input.userId;
    return allowed;
  }
}
