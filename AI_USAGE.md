# AI usage

**Tools:** Claude Code (Claude Opus 5.6) for planning, code, tests and drafts of these notes.

**Useful prompts and decisions**

- Asked for a plan from the assignment and job description before any code was written, then reviewed and approved it.
- Chose between options the AI offered:
  - TypeScript, although the AI recommended C#.
  - Verify `approvedBy` against a recorded approval instead of trusting the field.
  - A mock model behind an interface instead of a real LLM.

**What AI got wrong**

- The approved plan put `vendorId` inside the optional `requestedAction`, so a question-only run had no vendor to assess. It became a top-level field during implementation.
- The first `package.json` claimed Node 20 support, but the test runner needs 22.12 or later. Corrected after checking.
- (actually me) `maxRisk`, which enforces "the model can only raise risk", used a `!` assertion that hid an `undefined` result when called with no arguments. No caller did that. I questioned the `!` during review, and had the AI rewrite the function so the compiler requires at least one level.

**How the result was checked**

- Type check, 20 tests, and a clean install following the README.
- The AI broke eight safeguards one at a time in scratch copies (tenant filter, vendor tenant check, approval gate, self-approval, role check, model lowering risk, unverified evidence, audit before execution). The tests caught all eight.
- (actually me) during the code review, I realized I needed a deeper dive on the risk assessment logic

**What I changed manually**

- TODO (TJ): fill in after your review.
