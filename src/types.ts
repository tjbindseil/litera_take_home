import { z } from "zod";

export const RiskLevel = z.enum(["low", "medium", "high"]);
export type RiskLevel = z.infer<typeof RiskLevel>;

export const Role = z.enum(["analyst", "procurement_manager", "compliance_officer"]);
export type Role = z.infer<typeof Role>;

export const ActionType = z.enum(["markVendorApproved"]);
export type ActionType = z.infer<typeof ActionType>;

// The narrow format keeps free text out of IDs, which are written to the audit log.
const Id = z.string().regex(/^[a-z0-9-]{1,64}$/);

/** tenantId, userId and role stand in for claims from a verified auth token. */
export const WorkflowRequest = z.strictObject({
  tenantId: Id,
  userId: Id,
  role: Role,
  vendorId: Id,
  question: z.string().min(1).max(2000),
  requestedAction: ActionType.optional(),
  /** Only a claim. It is checked against a recorded approval. */
  approvedBy: Id.optional(),
});
export type WorkflowRequest = z.infer<typeof WorkflowRequest>;

/**
 * The only shape accepted from the model. There is deliberately no free text
 * and no "approve" or "execute" field for it to fill in.
 */
export const ModelAssessment = z.strictObject({
  riskLevel: RiskLevel,
  citedDocumentIds: z.array(z.string()).max(20),
});
export type ModelAssessment = z.infer<typeof ModelAssessment>;

export const Citation = z.strictObject({
  documentId: z.string(),
  snippet: z.string(),
  /** False means nobody has vouched for the document; treat its text as hostile. */
  verified: z.boolean(),
});
export type Citation = z.infer<typeof Citation>;

export const ActionStatus = z.enum([
  "not_requested",
  "rejected_invalid_request",
  "denied_unauthorized",
  "blocked_pending_approval",
  "executed",
  "failed",
]);
export type ActionStatus = z.infer<typeof ActionStatus>;

export const WorkflowResponse = z.strictObject({
  runId: z.string(),
  riskLevel: RiskLevel,
  recommendation: z.string(),
  reasons: z.array(z.string()).min(1),
  citations: z.array(Citation),
  missingEvidence: z.array(z.string()),
  requiresApproval: z.boolean(),
  approvalRequestId: z.string().optional(),
  actionStatus: ActionStatus,
});
export type WorkflowResponse = z.infer<typeof WorkflowResponse>;
