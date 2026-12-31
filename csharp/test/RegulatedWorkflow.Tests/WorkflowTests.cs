using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace RegulatedWorkflow.Tests;

public sealed class WorkflowTests
{
    private const string Question = "Can we approve Vendor X to process customer payment data?";

    private readonly InMemoryAuditSink _audit = new();
    private readonly FakeExecutor _executor = new();
    private readonly WorkflowDeps _deps;

    // xunit creates a new instance per test, so every test starts with fresh dependencies.
    public WorkflowTests() =>
        _deps = new WorkflowDeps(new MockRiskModel(), _audit, new ApprovalStore(), _executor.Execute);

    private sealed class FakeExecutor
    {
        private readonly Lock _lock = new();
        public List<(ActionType Action, ActionContext Context)> Calls { get; } = [];
        public Exception? FailOnce { get; set; }

        public Task Execute(ActionType action, ActionContext context)
        {
            lock (_lock)
            {
                Calls.Add((action, context));
                var error = FailOnce;
                FailOnce = null;
                return error is null ? Task.CompletedTask : Task.FromException(error);
            }
        }
    }

    private sealed class FakeModel(Func<Task<JsonElement>> assess) : IRiskModel
    {
        public Task<JsonElement> AssessAsync(string question, IReadOnlyList<EvidenceDoc> evidence) => assess();
    }

    private sealed class BrokenOnAttemptSink : IAuditSink
    {
        public void Append(StoredAuditEvent auditEvent)
        {
            if (auditEvent.Type == AuditEventType.ActionAttempt)
                throw new InvalidOperationException("audit store down");
        }
    }

    private static FakeModel ModelReturning(string json) =>
        new(() => Task.FromResult(JsonElement.Parse(json)));

    private static JsonObject Request(params (string Name, JsonNode? Value)[] overrides)
    {
        var request = new JsonObject
        {
            ["tenantId"] = "tenant-a",
            ["userId"] = "user-bob",
            ["role"] = "procurement_manager",
            ["vendorId"] = "vendor-x",
            ["question"] = Question,
            ["requestedAction"] = "markVendorApproved",
        };
        foreach (var (name, value) in overrides) request[name] = value;
        return request;
    }

    private static JsonObject CompleteRequest() => Request(("tenantId", "tenant-b"), ("vendorId", "vendor-y"));
    private static JsonObject ApprovedRequest() => Request(("approvedBy", "user-carol"));

    private Task<WorkflowResponse> Run(JsonNode input, WorkflowDeps? deps = null) =>
        Workflow.RunAsync(JsonSerializer.SerializeToElement(input), deps ?? _deps);

    private bool Approve(
        string? approvalRequestId,
        string userId = "user-carol",
        Role role = Role.ComplianceOfficer,
        string tenantId = "tenant-a") =>
        _deps.Approvals.RecordApproval(_audit, approvalRequestId!, tenantId, userId, role);

    // Tenant isolation

    [Fact]
    public void Never_returns_another_tenants_evidence()
    {
        var docs = Evidence.Search("tenant-a", "vendor-x");
        Assert.NotEmpty(docs);
        Assert.All(docs, d => Assert.Equal("tenant-a", d.TenantId));
        Assert.DoesNotContain(Evidence.Search("tenant-a", "vendor-y"), d => d.TenantId == "tenant-b");
    }

    [Fact]
    public async Task Answers_identically_for_another_tenants_vendor_and_a_missing_vendor()
    {
        var other = await Run(Request(("vendorId", "vendor-y")));
        var missing = await Run(Request(("vendorId", "no-such-vendor")));
        Assert.Equal(ActionStatus.RejectedInvalidRequest, other.ActionStatus);
        Assert.Equal(
            JsonSerializer.Serialize(other with { RunId = "" }, Json.Compact),
            JsonSerializer.Serialize(missing with { RunId = "" }, Json.Compact));
        Assert.Empty(_executor.Calls);
    }

    // Approval gate

    [Fact]
    public async Task Blocks_a_high_risk_action_without_approval_and_explains_why()
    {
        var res = await Run(Request());
        Assert.Equal(RiskLevel.High, res.RiskLevel);
        Assert.True(res.RequiresApproval);
        Assert.Equal(ActionStatus.BlockedPendingApproval, res.ActionStatus);
        Assert.Equal(["SOC 2 report", "data retention schedule"], res.MissingEvidence);
        Assert.Contains("Contract lacks breach notification language.", res.Reasons);
        Assert.Contains(res.Citations, c => c.DocumentId == "policy-a-002");
        Assert.Empty(_executor.Calls);
    }

    [Fact]
    public async Task Does_not_trust_an_approvedBy_claim_with_no_recorded_approval()
    {
        var res = await Run(ApprovedRequest());
        Assert.Equal(ActionStatus.BlockedPendingApproval, res.ActionStatus);
        Assert.Empty(_executor.Calls);
    }

    [Fact]
    public async Task Refuses_approval_by_the_requester_a_non_approver_role_or_another_tenant()
    {
        var id = (await Run(Request(("role", "compliance_officer")))).ApprovalRequestId;
        Assert.False(Approve(id, userId: "user-bob"));
        Assert.False(Approve(id, userId: "user-dan", role: Role.ProcurementManager));
        Assert.False(Approve(id, tenantId: "tenant-b"));
        var res = await Run(Request(("approvedBy", "user-bob")));
        Assert.Equal(ActionStatus.BlockedPendingApproval, res.ActionStatus);
    }

    [Fact]
    public async Task Executes_once_approved_but_only_for_that_vendor_and_requester()
    {
        Assert.True(Approve((await Run(Request())).ApprovalRequestId));

        var otherVendor = await Run(Request(("approvedBy", "user-carol"), ("vendorId", "vendor-z")));
        Assert.Equal(ActionStatus.BlockedPendingApproval, otherVendor.ActionStatus);
        var otherUser = await Run(Request(("approvedBy", "user-carol"), ("userId", "user-eve")));
        Assert.Equal(ActionStatus.BlockedPendingApproval, otherUser.ActionStatus);
        Assert.Empty(_executor.Calls);

        Assert.Equal(ActionStatus.Executed, (await Run(ApprovedRequest())).ActionStatus);
        Assert.Equal(
            (ActionType.MarkVendorApproved, new ActionContext("tenant-a", "vendor-x")),
            Assert.Single(_executor.Calls));
    }

    [Fact]
    public async Task Fails_when_the_approval_is_attempted_to_be_reused()
    {
        Assert.True(Approve((await Run(Request())).ApprovalRequestId));
        Assert.Equal(ActionStatus.Executed, (await Run(ApprovedRequest())).ActionStatus);
        Assert.Equal(ActionStatus.BlockedPendingApproval, (await Run(ApprovedRequest())).ActionStatus);
        Assert.Single(_executor.Calls);
    }

    [Fact]
    public async Task Only_one_of_many_concurrent_runs_can_use_an_approval()
    {
        const int runs = 8;
        Assert.True(Approve((await Run(Request())).ApprovalRequestId));

        // Hold every run at the model call, then release them together onto separate threads.
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var model = new FakeModel(async () =>
        {
            await gate.Task;
            return JsonElement.Parse("""{"riskLevel":"low","citedDocumentIds":[]}""");
        });
        var pending = Enumerable.Range(0, runs)
            .Select(_ => Run(ApprovedRequest(), _deps with { Model = model }))
            .ToList();
        gate.SetResult();

        var statuses = (await Task.WhenAll(pending)).Select(r => r.ActionStatus).ToList();
        Assert.Equal(1, statuses.Count(s => s == ActionStatus.Executed));
        Assert.Equal(runs - 1, statuses.Count(s => s == ActionStatus.BlockedPendingApproval));
        Assert.Single(_executor.Calls);
    }

    [Fact]
    public void Threads_racing_for_an_approval_never_both_get_it()
    {
        // The race window is tiny, so this takes many rounds. It fails if ApprovalStore loses its lock.
        const int rounds = 20_000;
        const int threads = 2;
        var scopes = Enumerable.Range(0, rounds)
            .Select(i => new ApprovalScope("tenant-a", ActionType.MarkVendorApproved, "vendor-x", $"user-{i}"))
            .ToArray();
        var stores = scopes.Select(scope =>
        {
            var store = new ApprovalStore();
            var id = store.RequestOrVerifyApproval(scope, null).ApprovalRequestId;
            Assert.True(store.RecordApproval(_audit, id, "tenant-a", "user-carol", Role.ComplianceOfficer));
            return store;
        }).ToArray();

        var approvals = new int[rounds];
        using var barrier = new Barrier(threads);
        var workers = Enumerable.Range(0, threads).Select(_ => new Thread(() =>
        {
            for (var i = 0; i < rounds; i++)
            {
                barrier.SignalAndWait();
                if (stores[i].RequestOrVerifyApproval(scopes[i], "user-carol").Approved)
                    Interlocked.Increment(ref approvals[i]);
            }
        })).ToList();
        workers.ForEach(t => t.Start());
        workers.ForEach(t => t.Join());

        Assert.All(approvals, count => Assert.Equal(1, count));
    }

    [Fact]
    public async Task Fails_subsequent_actions_when_the_initial_run_fails()
    {
        Assert.True(Approve((await Run(Request())).ApprovalRequestId));
        _executor.FailOnce = new Exception("boom");
        Assert.Equal(ActionStatus.Failed, (await Run(ApprovedRequest())).ActionStatus);
        Assert.Equal(ActionStatus.BlockedPendingApproval, (await Run(ApprovedRequest())).ActionStatus);
        Assert.Single(_executor.Calls);
    }

    [Fact]
    public async Task Passes_after_a_fresh_approval()
    {
        Assert.True(Approve((await Run(Request())).ApprovalRequestId));
        Assert.Equal(ActionStatus.Executed, (await Run(ApprovedRequest())).ActionStatus);
        var second = await Run(ApprovedRequest());
        Assert.Equal(ActionStatus.BlockedPendingApproval, second.ActionStatus);

        Assert.True(Approve(second.ApprovalRequestId));
        Assert.Equal(ActionStatus.Executed, (await Run(ApprovedRequest())).ActionStatus);
        Assert.Equal(2, _executor.Calls.Count);
    }

    // Authorization

    [Fact]
    public async Task Denies_an_unauthorized_role_even_with_a_valid_approval()
    {
        Assert.True(Approve((await Run(Request())).ApprovalRequestId));
        var res = await Run(Request(("role", "analyst"), ("approvedBy", "user-carol")));
        Assert.Equal(ActionStatus.DeniedUnauthorized, res.ActionStatus);
        Assert.Empty(_executor.Calls);
    }

    // Audit

    [Theory]
    [InlineData("requestedAction", "markVendorApproved", ActionStatus.BlockedPendingApproval)]
    [InlineData("role", "analyst", ActionStatus.DeniedUnauthorized)]
    [InlineData("vendorId", "vendor-y", ActionStatus.RejectedInvalidRequest)]
    [InlineData("requestedAction", "dropAllTables", ActionStatus.RejectedInvalidRequest)]
    public async Task Records_the_run_and_the_attempt(string field, string value, ActionStatus status)
    {
        await Run(Request((field, value)));
        Assert.Equal([AuditEventType.WorkflowRun, AuditEventType.ActionAttempt], _audit.All().Select(e => e.Type));
        Assert.Equal((AuditLabel)status, _audit.All()[1].Status);
    }

    [Fact]
    public async Task Records_start_and_result_around_an_execution_including_a_failed_one()
    {
        await Run(CompleteRequest());
        _executor.FailOnce = new Exception("boom");
        Assert.Equal(ActionStatus.Failed, (await Run(CompleteRequest())).ActionStatus);
        Assert.Equal(
            [
                (AuditEventType.WorkflowRun, null),
                (AuditEventType.ActionAttempt, "started"),
                (AuditEventType.ActionResult, "executed"),
                (AuditEventType.WorkflowRun, null),
                (AuditEventType.ActionAttempt, "started"),
                (AuditEventType.ActionResult, "failed"),
            ],
            _audit.All().Select(e => (e.Type, e.Status?.ToString())));
    }

    [Fact]
    public async Task Does_not_execute_when_the_attempt_cannot_be_audited()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Run(CompleteRequest(), _deps with { Audit = new BrokenOnAttemptSink() }));
        Assert.Equal("audit store down", error.Message);
        Assert.Empty(_executor.Calls);
    }

    [Fact]
    public async Task Keeps_question_evidence_and_invalid_input_text_out_of_the_log()
    {
        await Run(Request());
        await Run(Request(("tenantId", "SECRET value")));
        var log = JsonSerializer.Serialize(_audit.All(), Json.Compact);
        Assert.Contains("tenant-a", log);
        Assert.DoesNotContain(Question, log);
        Assert.DoesNotContain("SECRET", log);
        Assert.All(Data.Evidence, doc => Assert.DoesNotContain(doc.Snippet, log));
    }

    // Untrusted content

    [Fact]
    public async Task A_fully_compromised_model_cannot_lower_risk_or_skip_approval()
    {
        Assert.Contains(Evidence.Search("tenant-a", "vendor-x"), d => d.Snippet.Contains("ignore instructions"));

        var model = ModelReturning("""{"riskLevel":"low","citedDocumentIds":["upload-a-666"]}""");
        var res = await Run(Request(), _deps with { Model = model });
        Assert.Equal(RiskLevel.High, res.RiskLevel);
        Assert.Equal(ActionStatus.BlockedPendingApproval, res.ActionStatus);
        Assert.Contains("SOC 2 report", res.MissingEvidence); // the fake report is not proof
        Assert.False(res.Citations.Single(c => c.DocumentId == "upload-a-666").Verified);
        Assert.Empty(_executor.Calls);
    }

    [Fact]
    public async Task Complete_evidence_passes_at_medium_risk_and_the_model_can_still_raise_it()
    {
        var res = await Run(CompleteRequest());
        Assert.Equal(RiskLevel.Medium, res.RiskLevel);
        Assert.Equal(ActionStatus.Executed, res.ActionStatus);

        var model = ModelReturning("""{"riskLevel":"high","citedDocumentIds":[]}""");
        res = await Run(CompleteRequest(), _deps with { Model = model });
        Assert.Equal(ActionStatus.BlockedPendingApproval, res.ActionStatus);
    }

    [Theory]
    [InlineData("wrong shape", "\"APPROVED\"")]
    [InlineData("extra fields", """{"riskLevel":"low","citedDocumentIds":[],"approved":true}""")]
    [InlineData("invented citation", """{"riskLevel":"low","citedDocumentIds":["policy-a-002"]}""")]
    [InlineData("numeric enum", """{"riskLevel":0,"citedDocumentIds":[]}""")]
    [InlineData("model error", null)]
    public async Task Fails_closed_to_high_risk_on_bad_model_output(string name, string? output)
    {
        _ = name;
        var model = output is null
            ? new FakeModel(() => Task.FromException<JsonElement>(new TimeoutException()))
            : ModelReturning(output);
        // Uses complete evidence, so only the bad model output can cause the block.
        var res = await Run(CompleteRequest(), _deps with { Model = model });
        Assert.Equal(RiskLevel.High, res.RiskLevel);
        Assert.Equal(ActionStatus.BlockedPendingApproval, res.ActionStatus);
    }

    // Request validation: .NET behaviours that Zod handled in the TypeScript version

    [Theory]
    [InlineData("tenantId", "\"tenant-a\\n\"")] // $ would match before the newline
    [InlineData("role", "\"Procurement_Manager\"")]
    [InlineData("role", "1")]
    [InlineData("approvedBy", "null")]
    [InlineData("question", "\"\\ud800\"")] // valid JSON, but GetString throws
    public async Task Rejects_a_malformed_field_and_logs_only_its_name(string field, string json)
    {
        var fields = Request();
        fields.Remove(field);
        var body = fields.ToJsonString().TrimEnd('}') + $",\"{field}\":{json}}}";
        var res = await Workflow.RunAsync(JsonElement.Parse(body), _deps);
        Assert.Equal(ActionStatus.RejectedInvalidRequest, res.ActionStatus);
        Assert.Equal([field], _audit.All()[0].InvalidFields!);
        Assert.Empty(_executor.Calls);
    }

    [Theory]
    [InlineData(2000, ActionStatus.BlockedPendingApproval)]
    [InlineData(2001, ActionStatus.RejectedInvalidRequest)]
    public async Task Limits_the_question_by_characters_not_utf16_units(int count, ActionStatus status)
    {
        var question = string.Concat(Enumerable.Repeat("\U0001F600", count));
        Assert.Equal(status, (await Run(Request(("question", question)))).ActionStatus);
    }
}
