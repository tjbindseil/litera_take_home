import { EVIDENCE, VENDORS, type EvidenceDoc } from "./data.js";

/** Same answer for "does not exist" and "belongs to another tenant". */
export function vendorExists(tenantId: string, vendorId: string): boolean {
  return VENDORS.some((v) => v.tenantId === tenantId && v.vendorId === vendorId);
}

/** The only read path to evidence. tenantId is a required filter, not an option. */
export function searchEvidence(tenantId: string, vendorId: string): EvidenceDoc[] {
  return EVIDENCE.filter(
    (doc) => doc.tenantId === tenantId && (doc.vendorId === null || doc.vendorId === vendorId),
  );
}
