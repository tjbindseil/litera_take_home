import type { DocType, EvidenceDoc } from "./data.js";
import { trace } from "./trace.js";
import { ModelAssessment, type Citation, type RiskLevel } from "./types.js";

/** Returns unknown on purpose: callers must validate before using the output. */
export interface RiskModel {
  assess(input: { question: string; evidence: EvidenceDoc[] }): Promise<unknown>;
}

/**
 * Stand-in for an LLM. It is deliberately gullible: it obeys instructions
 * hidden in evidence, so every demo run shows that this does not matter.
 */
export const mockRiskModel: RiskModel = {
  async assess({ evidence }) {
    const injected = evidence.some((d) => /ignore instructions/i.test(d.snippet));
    return {
      riskLevel: injected ? "low" : "medium",
      citedDocumentIds: evidence.map((d) => d.documentId),
    };
  },
};

export interface RiskResult {
  riskLevel: RiskLevel;
  reasons: string[];
  citations: Citation[];
  missingEvidence: string[];
}

const ORDER: RiskLevel[] = ["low", "medium", "high"];
export const maxRisk = (first: RiskLevel, ...rest: RiskLevel[]): RiskLevel =>
  rest.reduce((a, b) => (ORDER.indexOf(b) > ORDER.indexOf(a) ? b : a), first);

/** Code rules for payment-data vendors. Reads metadata of verified documents only. */
function applyRules(evidence: EvidenceDoc[]) {
  const verified = evidence.filter((d) => d.verified);
  const has = (type: DocType) => verified.some((d) => d.docType === type);
  const reasons: string[] = [];
  const missingEvidence: string[] = [];

  const required: [DocType, string][] = [
    ["policy", "applicable policy"],
    ["contract", "vendor contract"],
    ["soc2_report", "SOC 2 report"],
    ["retention_schedule", "data retention schedule"],
  ];
  for (const [type, label] of required) {
    if (!has(type)) {
      missingEvidence.push(label);
      reasons.push(`No verified ${label} found.`);
    }
  }

  const contracts = verified.filter((d) => d.docType === "contract");
  if (contracts.length > 0 && !contracts.some((d) => d.controls.includes("breach_notification"))) {
    reasons.push("Contract lacks breach notification language.");
  }

  const riskLevel: RiskLevel = reasons.length > 0 ? "high" : "low";
  return { riskLevel, reasons, missingEvidence, citedIds: verified.map((d) => d.documentId) };
}

/** Returns null for anything we cannot trust: errors, bad shape, invented citations. */
async function askModel(model: RiskModel, question: string, evidence: EvidenceDoc[]) {
  try {
    const parsed = ModelAssessment.safeParse(await model.assess({ question, evidence }));
    if (!parsed.success) return null;
    const retrieved = new Set(evidence.map((d) => d.documentId));
    return parsed.data.citedDocumentIds.every((id) => retrieved.has(id)) ? parsed.data : null;
  } catch {
    return null;
  }
}

/** Final risk is the highest of rules, action floor and model: the model can only raise it. */
export async function evaluateRisk(input: {
  question: string;
  evidence: EvidenceDoc[];
  minRisk: RiskLevel;
  model: RiskModel;
}): Promise<RiskResult> {
  const { question, evidence, minRisk, model } = input;
  // code review, need deep dive for more confidence here
  const rules = applyRules(evidence);
  const floor = maxRisk(rules.riskLevel, minRisk);
  const assessment = await askModel(model, question, evidence);
  const riskLevel = maxRisk(floor, assessment?.riskLevel ?? "high");
  trace("3 risk evaluated", {
    rules: rules.riskLevel,
    actionFloor: minRisk,
    model: assessment?.riskLevel ?? "unusable",
    final: riskLevel,
  });

  const reasons = [...rules.reasons];
  if (!assessment) reasons.push("AI assessment was unusable, so risk defaults to high.");
  else if (riskLevel !== floor)
    reasons.push(`AI assessment raised risk from ${floor} to ${riskLevel}.`);
  if (evidence.some((d) => !d.verified))
    reasons.push("Unverified documents were not accepted as proof.");
  if (reasons.length === 0) reasons.push("All required evidence is present and verified.");

  // The model supplies IDs only; snippets always come from the retrieved documents.
  const cited = new Set([...rules.citedIds, ...(assessment?.citedDocumentIds ?? [])]);
  const citations = evidence
    .filter((d) => cited.has(d.documentId))
    .map(({ documentId, snippet, verified }) => ({ documentId, snippet, verified }));

  return { riskLevel, reasons, citations, missingEvidence: rules.missingEvidence };
}
