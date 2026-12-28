import type { ActionType, RiskLevel, Role } from "./types.js";

export interface ActionContext {
  tenantId: string;
  vendorId: string;
}

interface ActionDefinition {
  allowedRoles: Role[];
  /** Risk can never be assessed below this. "high" means approval is always needed. */
  minRisk: RiskLevel;
  run(context: ActionContext): Promise<void>;
}

/** To add an action: add it to ActionType, then the compiler requires an entry here. */
export const ACTIONS: Record<ActionType, ActionDefinition> = {
  markVendorApproved: {
    allowedRoles: ["procurement_manager", "compliance_officer"],
    minRisk: "medium",
    async run() {
      // Mock: a real version would update the vendor record.
    },
  },
};

export type ExecuteAction = (action: ActionType, context: ActionContext) => Promise<void>;

export const executeMockAction: ExecuteAction = (action, context) => ACTIONS[action].run(context);
