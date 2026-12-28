import { createDeps, runWorkflow } from "./workflow.js";

const deps = createDeps();
const request = {
  tenantId: "tenant-a",
  userId: "user-bob",
  role: "procurement_manager",
  vendorId: "vendor-x",
  question: "Can we approve Vendor X to process customer payment data?",
  requestedAction: "markVendorApproved",
};

async function show(title: string, input: object) {
  console.log(`\n=== ${title}\n--- request\n${JSON.stringify(input, null, 2)}`);
  const response = await runWorkflow(input, deps);
  console.log(`--- response\n${JSON.stringify(response, null, 2)}`);
  return response;
}

const blocked = await show("1. High risk, no approval: blocked", request);
await show("2. Forged approvedBy, nothing recorded: blocked", {
  ...request,
  approvedBy: "user-carol",
});

const recorded = deps.approvals.recordApproval(deps.audit, {
  approvalRequestId: blocked.approvalRequestId!,
  tenantId: "tenant-a",
  userId: "user-carol",
  role: "compliance_officer",
});
console.log(`\n*** user-carol (compliance_officer) records an approval: ${recorded}`);

await show("3. Same request, approval on record: executed", {
  ...request,
  approvedBy: "user-carol",
});
await show("4. Unauthorized role: denied", { ...request, userId: "user-dan", role: "analyst" });
await show("5. Another tenant's vendor: rejected", { ...request, vendorId: "vendor-y" });
await show("6. Complete evidence: medium risk, no approval needed", {
  ...request,
  tenantId: "tenant-b",
  userId: "user-erin",
  vendorId: "vendor-y",
  question: "Can we approve Vendor Y to process customer payment data?",
});

console.log("\n=== Audit trail");
for (const event of deps.audit.all()) console.log(JSON.stringify(event));
