# Threat notes: top 3 risks

**1. Forged identity or approval**

- _Risk:_ `tenantId`, `userId` and `role` come from the caller. Anyone who can set them can cross tenants or act as an approver.
- _Now:_ `approvedBy` alone does nothing. It must match a recorded approval by a compliance officer who is not the requester, scoped to one tenant, action, vendor and requester.
- _Next:_ take identity from verified tokens, and require step-up authentication to approve.

**2. Prompt injection and poisoned evidence**

- _Risk:_ a vendor document tells the model to approve, or poses as a SOC 2 report.
- _Now:_ rules ignore document text and unverified documents. The model can only raise risk, has no tools, and returns no free text. Tests assume it is fully compromised.
- _Remaining:_ the `verified` flag and metadata are trusted, so a mistake or insider at ingestion defeats the rules. Injected text also reaches human approvers in citations.
- _Next:_ two-person verification with provenance and document hashes; display unverified text clearly marked and escaped.

**3. Stale or replayed approval**

- _Risk:_ an approval has no expiry, can be reused, and stays valid after evidence changes. A retry could execute twice.
- _Now:_ approvals are narrowly scoped, and every attempt is audited before it runs.
- _Next:_ single-use, expiring approvals bound to an evidence hash, plus idempotency keys enforced by a unique constraint.
