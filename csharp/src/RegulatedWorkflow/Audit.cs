using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RegulatedWorkflow;

public enum AuditEventType
{
    [JsonStringEnumMemberName("workflow_run")] WorkflowRun,
    [JsonStringEnumMemberName("action_attempt")] ActionAttempt,
    [JsonStringEnumMemberName("action_result")] ActionResult,
    [JsonStringEnumMemberName("approval_recorded")] ApprovalRecorded,
    [JsonStringEnumMemberName("approval_refused")] ApprovalRefused,
}

/// <summary>
/// A closed set of names: any enum value from the domain, plus the audit-only ones below.
/// The private constructor means free text cannot reach the log through it.
/// </summary>
[JsonConverter(typeof(Converter))]
public sealed record AuditLabel
{
    private readonly string _name;
    private AuditLabel(string name) => _name = name;

    /// <summary>An action was requested, but the request was malformed.</summary>
    public static readonly AuditLabel Invalid = new("invalid");

    /// <summary>Written before execution; a matching ActionResult event must follow.</summary>
    public static readonly AuditLabel Started = new("started");

    public static implicit operator AuditLabel(ActionType action) => new(WireName<ActionType>.Of(action));
    public static implicit operator AuditLabel(ActionStatus status) => new(WireName<ActionStatus>.Of(status));

    public override string ToString() => _name;

    private sealed class Converter : JsonConverter<AuditLabel>
    {
        public override AuditLabel Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
            throw new NotSupportedException("Audit labels are write-only.");

        public override void Write(Utf8JsonWriter writer, AuditLabel value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value._name);
    }
}

/// <summary>IDs, enums and statuses only. Never add question or evidence text here.</summary>
public record AuditEvent
{
    public required AuditEventType Type { get; init; }

    /// <summary>Workflow run ID, or approval request ID for approval events.</summary>
    public required string CorrelationId { get; init; }
    public required string TenantId { get; init; }
    public required string UserId { get; init; }
    public string? VendorId { get; init; }
    public AuditLabel? Action { get; init; }
    public AuditLabel? Status { get; init; }
    public RiskLevel? RiskLevel { get; init; }
    public IReadOnlyList<string>? DocumentIds { get; init; }
    public string? ApprovedBy { get; init; }

    /// <summary>Names of request fields that failed validation, never their values.</summary>
    public IReadOnlyList<string>? InvalidFields { get; init; }
}

public sealed record StoredAuditEvent : AuditEvent
{
    [SetsRequiredMembers]
    public StoredAuditEvent(AuditEvent auditEvent) : base(auditEvent) { }

    public string EventId { get; } = Guid.NewGuid().ToString();
    public string Timestamp { get; } =
        DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
}

public interface IAuditSink
{
    void Append(StoredAuditEvent auditEvent);
}

public sealed class InMemoryAuditSink : IAuditSink
{
    private readonly Lock _lock = new();
    private readonly List<StoredAuditEvent> _events = [];

    public void Append(StoredAuditEvent auditEvent)
    {
        lock (_lock) _events.Add(auditEvent);
    }

    public IReadOnlyList<StoredAuditEvent> All()
    {
        lock (_lock) return _events.ToArray();
    }
}

public static class AuditSinkExtensions
{
    /// <summary>Exceptions propagate deliberately: if we cannot audit, we must not act.</summary>
    public static void Write(this IAuditSink sink, AuditEvent auditEvent) =>
        sink.Append(new StoredAuditEvent(auditEvent));
}
