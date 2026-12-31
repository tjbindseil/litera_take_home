namespace RegulatedWorkflow;

public static class Evidence
{
    /// <summary>Same answer for "does not exist" and "belongs to another tenant".</summary>
    public static bool VendorExists(string tenantId, string vendorId) =>
        Data.Vendors.Any(v => v.TenantId == tenantId && v.VendorId == vendorId);

    /// <summary>The only read path to evidence. tenantId is a required filter, not an option.</summary>
    public static IReadOnlyList<EvidenceDoc> Search(string tenantId, string vendorId) =>
        Data.Evidence
            .Where(d => d.TenantId == tenantId && (d.VendorId is null || d.VendorId == vendorId))
            .ToList();
}
