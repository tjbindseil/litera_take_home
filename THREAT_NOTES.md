# Threat notes: top 3 risks

**1. Forged identity or approval**
- *Risk:* `tenantId`, `userId` and `role` come from the caller. Anyone who can set them can cross tenants or act as an approver.
- *Now:* `approvedBy` alone does nothing. It must match a recorded approval by a compliance officer who is not the requester, scoped to one tenant, action, vendor and requester.
- *Next:* take identity from verified tokens, and require step-up authentication to approve.

**2. Prompt injection and poisoned evidence**
- *Risk:* a vendor document tells the model to approve, or poses as a SOC 2 report.
- *Now:* rules ignore document text and unverified documents. The model can only raise risk, has no tools, and returns no free text. Tests assume it is fully compromised.
- *Remaining:* the `verified` flag and metadata are trusted, so a mistake or insider at ingestion defeats the rules. Injected text also reaches human approvers in citations.
- *Next:* two-person verification with provenance and document hashes; display unverified text clearly marked and escaped.

**3. Stale or replayed approval**
- *Risk:* an approval has no expiry, can be reused, and stays valid after evidence changes. A retry could execute twice.
- *Now:* approvals are narrowly scoped, and every attempt is audited before it runs.
- *Next:* single-use, expiring approvals bound to an evidence hash, plus idempotency keys enforced by a unique constraint.
