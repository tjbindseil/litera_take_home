namespace RegulatedWorkflow;

public sealed record ActionContext(string TenantId, string VendorId);

/// <param name="MinRisk">Risk can never be assessed below this. High means approval is always needed.</param>
public sealed record ActionDefinition(
    IReadOnlyList<Role> AllowedRoles,
    RiskLevel MinRisk,
    Func<ActionContext, Task> Run);

public delegate Task ExecuteAction(ActionType action, ActionContext context);

public static class Actions
{
    private static readonly ActionDefinition MarkVendorApproved = new(
        AllowedRoles: [Role.ProcurementManager, Role.ComplianceOfficer],
        MinRisk: RiskLevel.Medium,
        // Mock: a real version would update the vendor record.
        Run: _ => Task.CompletedTask);

    /// <summary>To add an action: add it to ActionType, then the compiler requires an entry here.</summary>
    public static ActionDefinition Get(ActionType action) => action switch
    {
        ActionType.MarkVendorApproved => MarkVendorApproved,
    };

    public static Task ExecuteMock(ActionType action, ActionContext context) => Get(action).Run(context);
}
