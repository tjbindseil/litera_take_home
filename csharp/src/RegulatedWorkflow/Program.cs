using System.Text.Json;
using System.Text.Json.Nodes;
using RegulatedWorkflow;

var audit = new InMemoryAuditSink();
var deps = new WorkflowDeps(new MockRiskModel(), audit, new ApprovalStore(), Actions.ExecuteMock);

var blocked = await Show("1. High risk, no approval: blocked", Request());
await Show("2. Forged approvedBy, nothing recorded: blocked", Request(("approvedBy", "user-carol")));

var recorded = deps.Approvals.RecordApproval(
    audit, blocked.ApprovalRequestId!, tenantId: "tenant-a", userId: "user-carol", Role.ComplianceOfficer);
Console.WriteLine($"\n*** user-carol (compliance_officer) records an approval: {(recorded ? "true" : "false")}");

await Show("3. Same request, approval on record: executed", Request(("approvedBy", "user-carol")));
await Show("4. Unauthorized role: denied", Request(("userId", "user-dan"), ("role", "analyst")));
await Show("5. Another tenant's vendor: rejected", Request(("vendorId", "vendor-y")));
await Show("6. Complete evidence: medium risk, no approval needed", Request(
    ("tenantId", "tenant-b"),
    ("userId", "user-erin"),
    ("vendorId", "vendor-y"),
    ("question", "Can we approve Vendor Y to process customer payment data?")));

Console.WriteLine("\n=== Audit trail");
foreach (var auditEvent in audit.All())
    Console.WriteLine(JsonSerializer.Serialize(auditEvent, Json.Compact));

static JsonObject Request(params (string Name, string Value)[] overrides)
{
    var request = new JsonObject
    {
        ["tenantId"] = "tenant-a",
        ["userId"] = "user-bob",
        ["role"] = "procurement_manager",
        ["vendorId"] = "vendor-x",
        ["question"] = "Can we approve Vendor X to process customer payment data?",
        ["requestedAction"] = "markVendorApproved",
    };
    foreach (var (name, value) in overrides) request[name] = value;
    return request;
}

async Task<WorkflowResponse> Show(string title, JsonObject input)
{
    Console.WriteLine($"\n=== {title}\n--- request\n{input.ToJsonString(Json.Indented)}");
    var response = await Workflow.RunAsync(JsonSerializer.SerializeToElement(input), deps);
    Console.WriteLine($"--- response\n{JsonSerializer.Serialize(response, Json.Indented)}");
    return response;
}
