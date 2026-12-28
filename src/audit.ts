import { randomUUID } from "node:crypto";
import type { ActionStatus, ActionType, RiskLevel } from "./types.js";

/** IDs, enums and statuses only. Never add question or evidence text here. */
export interface AuditEvent {
  type:
    | "workflow_run"
    | "action_attempt"
    | "action_result"
    | "approval_recorded"
    | "approval_refused";
  /** Workflow run ID, or approval request ID for approval events. */
  correlationId: string;
  tenantId: string;
  userId: string;
  vendorId?: string;
  action?: ActionType | "invalid";
  /** "started" is written before execution; a matching action_result must follow. */
  status?: ActionStatus | "started";
  riskLevel?: RiskLevel;
  documentIds?: string[];
  approvedBy?: string;
  /** Names of request fields that failed validation, never their values. */
  invalidFields?: string[];
}

export type StoredAuditEvent = Readonly<AuditEvent & { eventId: string; timestamp: string }>;

export interface AuditSink {
  append(event: StoredAuditEvent): void;
}

export class InMemoryAuditSink implements AuditSink {
  private readonly events: StoredAuditEvent[] = [];
  append(event: StoredAuditEvent): void {
    this.events.push(event);
  }
  all(): readonly StoredAuditEvent[] {
    return [...this.events];
  }
}

/** Errors propagate deliberately: if we cannot audit, we must not act. */
export function writeAuditEvent(sink: AuditSink, event: AuditEvent): void {
  sink.append(
    Object.freeze({ eventId: randomUUID(), timestamp: new Date().toISOString(), ...event }),
  );
}
