/**
 * Developer tracing, off unless TRACE=1. Goes to stderr so stdout stays clean.
 * Same rule as the audit log: IDs and statuses only, never question or evidence text.
 */
export function trace(step: string, details: Record<string, unknown> = {}): void {
  if (process.env.TRACE === "1") console.error(`[trace] ${step}`, JSON.stringify(details));
}
