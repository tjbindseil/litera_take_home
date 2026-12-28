# Production notes

**Auth**

- Take tenant, user and role from a verified OIDC token (such as Entra ID), never the request body.
- Put approval on its own endpoint with step-up authentication; approvers sign in themselves.

**Tenant isolation**

- Enforce it twice: a mandatory tenant filter in code, and database row-level security.
- Partition search indexes, caches and blob storage by tenant. Consider per-tenant encryption keys.
- Run cross-tenant tests in CI against the real data store.

**Approvals**

- Make approvals expire, and allow each to be used once.
- Bind each approval to a hash of the evidence and risk result, so new evidence invalidates it. Today an approval stays valid if the evidence changes.

**Retries and idempotency**

- Today, repeating an approved request executes it again.
- Require an idempotency key, with a unique constraint on tenant, action, vendor and approval ID.
- In one transaction: consume the approval, insert the execution row, and write an outbox message. A worker runs the action and passes the key to the downstream system.
- Retry only transient failures, with backoff. A timeout means "unknown", so check downstream before retrying.

**Audit storage**

- Append-only store with immutability (such as WORM blob storage) and hash chaining; the app identity can insert but not update or delete.
- Alert on a `started` event with no `action_result`: the action may have run without its outcome being recorded.
- Record the model, prompt and rule versions with each decision.

**Observability**

- Trace each step using the run ID. Log IDs and statuses only, as the audit log does now.
- Track block rate, unusable model output, how often the model raises risk, approval wait time, and refused approvals.

**Real LLM**

- Implement `RiskModel` with structured output, a timeout and a circuit breaker. Failure already falls back to high risk.
- Give the model no tools or credentials. Run an evaluation set, including injection cases, before changing a model or prompt.

**Rate limiting and scale**

- Per-tenant and per-user limits, plus a token budget per tenant.
- The orchestrator can be stateless once approvals and audit are stored externally. Move slow model calls to a queue.

**Legal and compliance**

- Set retention and legal-hold rules for evidence and audit data; support regional data residency.
- Get zero-retention, no-training terms from the model provider. Respect privilege and ethical walls inside a tenant, not only between tenants.
- Have compliance own and version the risk rules, with periodic access and approval reviews.
