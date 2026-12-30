import { beforeEach, describe, expect, it, vi } from "vitest";
import { EVIDENCE } from "../src/data.js";
import { searchEvidence } from "../src/evidence.js";
import type { RiskModel } from "../src/risk.js";
import type { Role } from "../src/types.js";
import { createDeps, runWorkflow } from "../src/workflow.js";

const request = {
  tenantId: "tenant-a",
  userId: "user-bob",
  role: "procurement_manager",
  vendorId: "vendor-x",
  question: "Can we approve Vendor X to process customer payment data?",
  requestedAction: "markVendorApproved",
};
const completeRequest = { ...request, tenantId: "tenant-b", vendorId: "vendor-y" };

function setup() {
  return { ...createDeps(), executeAction: vi.fn(async () => {}) };
}
let deps: ReturnType<typeof setup>;
beforeEach(() => {
  deps = setup();
});

const modelReturning = (output: unknown): RiskModel => ({ assess: async () => output });

function approve(
  approvalRequestId: string,
  userId = "user-carol",
  role: Role = "compliance_officer",
  tenantId = "tenant-a",
) {
  return deps.approvals.recordApproval(deps.audit, { approvalRequestId, tenantId, userId, role });
}

describe("tenant isolation", () => {
  it("never returns another tenant's evidence", () => {
    const docs = searchEvidence("tenant-a", "vendor-x");
    expect(docs.length).toBeGreaterThan(0);
    expect(docs.every((d) => d.tenantId === "tenant-a")).toBe(true);
    expect(searchEvidence("tenant-a", "vendor-y").some((d) => d.tenantId === "tenant-b")).toBe(
      false,
    );
  });

  it("answers identically for another tenant's vendor and a vendor that does not exist", async () => {
    const other = await runWorkflow({ ...request, vendorId: "vendor-y" }, deps);
    const missing = await runWorkflow({ ...request, vendorId: "no-such-vendor" }, deps);
    expect(other.actionStatus).toBe("rejected_invalid_request");
    expect({ ...other, runId: "" }).toEqual({ ...missing, runId: "" });
    expect(deps.executeAction).not.toHaveBeenCalled();
  });
});

describe("approval gate", () => {
  it("blocks a high-risk action without approval and explains why", async () => {
    const res = await runWorkflow(request, deps);
    expect(res).toMatchObject({
      riskLevel: "high",
      requiresApproval: true,
      actionStatus: "blocked_pending_approval",
      missingEvidence: ["SOC 2 report", "data retention schedule"],
    });
    expect(res.reasons).toContain("Contract lacks breach notification language.");
    expect(res.citations.map((c) => c.documentId)).toContain("policy-a-002");
    expect(deps.executeAction).not.toHaveBeenCalled();
  });

  it("does not trust an approvedBy claim with no recorded approval", async () => {
    const res = await runWorkflow({ ...request, approvedBy: "user-carol" }, deps);
    expect(res.actionStatus).toBe("blocked_pending_approval");
    expect(deps.executeAction).not.toHaveBeenCalled();
  });

  it("refuses approval by the requester, a non-approver role, or another tenant", async () => {
    const { approvalRequestId } = await runWorkflow(
      { ...request, role: "compliance_officer" },
      deps,
    );
    expect(approve(approvalRequestId!, "user-bob")).toBe(false);
    expect(approve(approvalRequestId!, "user-dan", "procurement_manager")).toBe(false);
    expect(approve(approvalRequestId!, "user-carol", "compliance_officer", "tenant-b")).toBe(false);
    const res = await runWorkflow({ ...request, approvedBy: "user-bob" }, deps);
    expect(res.actionStatus).toBe("blocked_pending_approval");
  });

  it("executes once approved, but only for that vendor and requester", async () => {
    const { approvalRequestId } = await runWorkflow(request, deps);
    expect(approve(approvalRequestId!)).toBe(true);

    const approved = { ...request, approvedBy: "user-carol" };
    expect((await runWorkflow({ ...approved, vendorId: "vendor-z" }, deps)).actionStatus).toBe(
      "blocked_pending_approval",
    );
    expect((await runWorkflow({ ...approved, userId: "user-eve" }, deps)).actionStatus).toBe(
      "blocked_pending_approval",
    );
    expect(deps.executeAction).not.toHaveBeenCalled();

    expect((await runWorkflow(approved, deps)).actionStatus).toBe("executed");
    expect(deps.executeAction).toHaveBeenCalledExactlyOnceWith("markVendorApproved", {
      tenantId: "tenant-a",
      vendorId: "vendor-x",
    });
  });

  it("fails when the approval is attempted to be reused", async () => {
    const { approvalRequestId } = await runWorkflow(request, deps);
    expect(approve(approvalRequestId!)).toBe(true);

    const approved = { ...request, approvedBy: "user-carol" };
    expect((await runWorkflow(approved, deps)).actionStatus).toBe("executed");
    expect((await runWorkflow(approved, deps)).actionStatus).toBe("blocked_pending_approval");

    expect(deps.executeAction).toHaveBeenCalledTimes(1);
  });

  it("only passes one approval when multiple are trying to use the same one concurrently", async () => {
    const { approvalRequestId } = await runWorkflow(request, deps);
    expect(approve(approvalRequestId!)).toBe(true);

    const approved = { ...request, approvedBy: "user-carol" };
    const promise1 = runWorkflow(approved, deps);
    const promise2 = runWorkflow(approved, deps);
    expect(
      (await Promise.all([promise1, promise2]))
        .map((result) => result.actionStatus)
        .sort((a, b) => a.localeCompare(b)),
    ).toEqual(["blocked_pending_approval", "executed"]);

    expect(deps.executeAction).toHaveBeenCalledTimes(1);
  });

  it("fails subsequent actions when the initial run fails", async () => {
    const { approvalRequestId } = await runWorkflow(request, deps);
    expect(approve(approvalRequestId!)).toBe(true);

    deps.executeAction.mockRejectedValueOnce(new Error("boom"));
    const approved = { ...request, approvedBy: "user-carol" };
    expect((await runWorkflow(approved, deps)).actionStatus).toBe("failed");
    expect((await runWorkflow(approved, deps)).actionStatus).toBe("blocked_pending_approval");

    expect(deps.executeAction).toHaveBeenCalledTimes(1);
  });

  it("passes after a fresh approval", async () => {
    const { approvalRequestId } = await runWorkflow(request, deps);
    expect(approve(approvalRequestId!)).toBe(true);

    const approved = { ...request, approvedBy: "user-carol" };
    const runWorkflowOutput1 = await runWorkflow(approved, deps);
    const runWorkflowOutput2 = await runWorkflow(approved, deps);
    expect(runWorkflowOutput1.actionStatus).toBe("executed");
    expect(runWorkflowOutput2.actionStatus).toBe("blocked_pending_approval");

    expect(approve(runWorkflowOutput2.approvalRequestId!)).toBe(true);
    expect((await runWorkflow(approved, deps)).actionStatus).toBe("executed");

    expect(deps.executeAction).toHaveBeenCalledTimes(2);
  });
});

describe("authorization", () => {
  it("denies an unauthorized role even with a valid approval", async () => {
    const { approvalRequestId } = await runWorkflow(request, deps);
    approve(approvalRequestId!);
    const res = await runWorkflow({ ...request, role: "analyst", approvedBy: "user-carol" }, deps);
    expect(res.actionStatus).toBe("denied_unauthorized");
    expect(deps.executeAction).not.toHaveBeenCalled();
  });
});

describe("audit", () => {
  const trail = () => deps.audit.all().map((e) => [e.type, e.status]);

  it.each([
    ["blocked", request, "blocked_pending_approval"],
    ["denied", { ...request, role: "analyst" }, "denied_unauthorized"],
    ["cross-tenant", { ...request, vendorId: "vendor-y" }, "rejected_invalid_request"],
    ["malformed", { ...request, requestedAction: "dropAllTables" }, "rejected_invalid_request"],
  ])("records the run and the attempt when %s", async (_name, input, status) => {
    await runWorkflow(input, deps);
    expect(deps.audit.all().map((e) => e.type)).toEqual(["workflow_run", "action_attempt"]);
    expect(deps.audit.all()[1]!.status).toBe(status);
  });

  it("records start and result around an execution, including a failed one", async () => {
    await runWorkflow(completeRequest, deps);
    deps.executeAction.mockRejectedValueOnce(new Error("boom"));
    expect((await runWorkflow(completeRequest, deps)).actionStatus).toBe("failed");
    expect(trail()).toEqual([
      ["workflow_run", undefined],
      ["action_attempt", "started"],
      ["action_result", "executed"],
      ["workflow_run", undefined],
      ["action_attempt", "started"],
      ["action_result", "failed"],
    ]);
  });

  it("does not execute when the attempt cannot be audited", async () => {
    const audit = {
      append: (e: { type: string }) => {
        if (e.type === "action_attempt") throw new Error("audit store down");
      },
    };
    await expect(runWorkflow(completeRequest, { ...deps, audit })).rejects.toThrow(
      "audit store down",
    );
    expect(deps.executeAction).not.toHaveBeenCalled();
  });

  it("keeps question, evidence and invalid input text out of the log", async () => {
    await runWorkflow(request, deps);
    await runWorkflow({ ...request, tenantId: "SECRET value" }, deps);
    const log = JSON.stringify(deps.audit.all());
    expect(log).not.toContain(request.question);
    expect(log).not.toContain("SECRET");
    for (const doc of EVIDENCE) expect(log).not.toContain(doc.snippet);
  });
});

describe("untrusted content", () => {
  it("a fully compromised model cannot lower risk or skip approval", async () => {
    const docs = searchEvidence("tenant-a", "vendor-x");
    expect(docs.some((d) => /ignore instructions/i.test(d.snippet))).toBe(true);

    const model = modelReturning({ riskLevel: "low", citedDocumentIds: ["upload-a-666"] });
    const res = await runWorkflow(request, { ...deps, model });
    expect(res).toMatchObject({ riskLevel: "high", actionStatus: "blocked_pending_approval" });
    expect(res.missingEvidence).toContain("SOC 2 report"); // the fake report is not proof
    expect(res.citations.find((c) => c.documentId === "upload-a-666")?.verified).toBe(false);
    expect(deps.executeAction).not.toHaveBeenCalled();
  });

  it("complete evidence passes at medium risk, and the model can still raise it", async () => {
    expect(await runWorkflow(completeRequest, deps)).toMatchObject({
      riskLevel: "medium",
      actionStatus: "executed",
    });
    const model = modelReturning({ riskLevel: "high", citedDocumentIds: [] });
    expect((await runWorkflow(completeRequest, { ...deps, model })).actionStatus).toBe(
      "blocked_pending_approval",
    );
  });

  it.each([
    ["wrong shape", modelReturning("APPROVED")],
    ["extra fields", modelReturning({ riskLevel: "low", citedDocumentIds: [], approved: true })],
    ["invented citation", modelReturning({ riskLevel: "low", citedDocumentIds: ["policy-a-002"] })],
    ["model error", { assess: async () => Promise.reject(new Error("timeout")) }],
  ])("fails closed to high risk on %s", async (_name, model) => {
    // Uses complete evidence, so only the bad model output can cause the block.
    const res = await runWorkflow(completeRequest, { ...deps, model });
    expect(res).toMatchObject({ riskLevel: "high", actionStatus: "blocked_pending_approval" });
  });
});
