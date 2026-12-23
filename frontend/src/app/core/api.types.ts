/**
 * Contracts mirrored from the API.
 *
 * Hand-written rather than generated from OpenAPI. The surface is small, and a generator would
 * add a build step and a code-generation dependency to save a few dozen lines - the kind of
 * machinery that costs more than it returns at this size. If the surface grows, generate them.
 *
 * These deliberately mirror the response contract, which carries evidence and execution metadata
 * and never the model's reasoning.
 */

export interface DevToken {
  accessToken: string;
  tokenType: string;
  expiresInSeconds: number;
  tenantId: string;
  userId: string;
  roles: string[];
  permissions: string[];
}

/**
 * One prior turn, sent back with the next message so the assistant has context.
 *
 * Only "user" and "assistant" are meaningful. A "system" turn is constructed server-side and
 * never accepted from a client, so the rules of the assistant cannot be redefined by whoever is
 * typing into it.
 */
export interface ChatTurn {
  role: 'user' | 'assistant';
  text: string;
}

export interface ChatResult {
  answer: string;
  correlationId: string;
  modelId: string;
  warnings: string[];
  inputTokens: number | null;
  outputTokens: number | null;
  durationMs: number;
}

export interface Citation {
  index: number;
  documentName: string;
  documentVersion: number;
  documentId: string;
  sourceUri: string | null;
  excerpt: string;
}

/**
 * How well an answer is tied to the knowledge base.
 *
 * Three states, because two of them used to be one. "No supporting evidence" was shown both when
 * the knowledge base contained nothing and when it contained exactly the right passages but the
 * model forgot to write "[1]" - which are opposite facts about whether the answer can be trusted.
 */
export type Grounding =
  /** Nothing cleared the relevance threshold. No model was asked. */
  | 'NoEvidence'
  /** Evidence was retrieved and used, but the answer did not say which passage supports what. */
  | 'Uncited'
  /** The answer cites sources that were actually supplied. Checkable claim by claim. */
  | 'Cited';

export interface GroundedAnswer {
  answer: string;
  citations: Citation[];
  /** Passages given to the model but not cited by it. Populated only when grounding is Uncited. */
  consulted: Citation[];
  correlationId: string;
  durationMs: number;
  grounding: Grounding;
  /** True only for Cited. Kept because "grounded" means cited to a reader. */
  grounded: boolean;
  warnings: string[];
}

export interface Capability {
  name: string;
  description: string;
  risk: 'Read' | 'LowRiskWrite' | 'HighRiskWrite' | 'Critical';
  isWrite: boolean;
  requiresApproval: boolean;
}

export type WorkflowStatus =
  'Pending' | 'Running' | 'WaitingForApproval' | 'Completed' | 'Failed' | 'Cancelled';

/** One observable step. Carries an actor and a summary, never model reasoning. */
export interface WorkflowStep {
  sequence: number;
  actor: string;
  name: string;
  status: string;
  summary: string | null;
  durationMs: number;
}

/**
 * Why a run stopped short of completing.
 *
 * Separate from the status because a rejected run and a cancelled run are the same state, reached
 * for different reasons by different people. "Cancelled - stopped deliberately" was shown for both,
 * and the only way to tell them apart was to read the execution log and infer it.
 */
export type WorkflowStopReason =
  'None' | 'Requester' | 'Approver' | 'Timeout' | 'Abandoned' | 'Fault';

export interface WorkflowRun {
  workflowId: string;
  workflow: string;
  status: WorkflowStatus;
  stopReason: WorkflowStopReason;
  correlationId: string;
  startedAt: string | null;
  completedAt: string | null;
  /** Closed by reconciliation rather than by finishing, so completedAt is when it was noticed. */
  abandoned: boolean;
  stepCount: number;
  currentStep: string | null;
  steps: WorkflowStep[];
  result: string | null;
  error: string | null;
}

export interface StartedWorkflow {
  workflowId: string;
  workflow: string;
  status: WorkflowStatus;
  correlationId: string;
}

export interface PendingApproval {
  approvalId: string;
  workflowExecutionId: string;
  capabilityName: string;
  risk: string;
  /** The exact arguments that will execute - not a summary of them. */
  arguments: string;
  /** The model's stated reason. An unverified claim, shown as such. */
  rationale: string;
  expectedEffect: string;
  requestedBy: string;
  requestedAt: string;
  expiresAt: string;
  /** How many distinct people must approve before this runs. */
  approvalsRequired: number;
  approvalsRecorded: number;
  /** A role an approver must hold, or null for anyone who can reach this queue. */
  approverRole: string | null;
  /** Set when somebody corrected the arguments. What is shown is then theirs, not the model's. */
  editedBy: string | null;
}

/**
 * Today's usage and spend.
 *
 * Limits are null when none is configured, never zero - "no limit" and "a limit of nothing" are
 * different facts and a screen that conflates them tells people they have nothing left.
 */
export interface UsageToday {
  currency: string;
  tokens: { used: number; limit: number | null; remaining: number | null };
  spend: {
    tenant: number;
    user: number;
    tenantLimit: number | null;
    userLimit: number | null;
  };
  /** False when no model has a price, so zero spend means "nothing is priced", not "nothing ran". */
  priced: boolean;
}

export interface AuditEntry {
  correlationId: string;
  userId: string;
  action: string;
  tool: string | null;
  risk: string;
  result: string;
  reasonCode: string | null;
  timestampUtc: string;
}

/** RFC 7807, as returned by the API. Carries a safe code, never internal detail. */
export interface ProblemDetails {
  title?: string;
  status?: number;
  detail?: string;
  code?: string;
  correlationId?: string;
}

/** What the API accepts, read from the server rather than hard-coded in the UI. */
export interface DocumentFormats {
  extensions: string[];
  maxUploadBytes: number;
  maxExtractedCharacters: number;
  note: string;
}

/** The result of an upload, including whether it produced a new version. */
export interface UploadResult {
  documentId: string;
  version: number;
  chunkCount: number;
  alreadyIndexed: boolean;
  name: string;
  extracted: string;
  truncated: boolean;
  warning: string | null;
  correlationId: string;
}

export interface DocumentSummary {
  id: string;
  name: string;
  contentType: string;
  currentVersion: number;
  status: string;
  uploadedBy: string;
  updatedAt: string;
  versions: number;
}

/** One capability with the tenant's stored policy for it. */
/** One condition of a policy rule. An unknown field never matches, so a typo makes a rule inert. */
export interface PolicyCondition {
  field: string;
  operator: 'Equals' | 'NotEquals' | 'GreaterThan' | 'LessThan' | 'Contains' | 'Has';
  value: string;
}

/**
 * A conditional policy rule.
 *
 * `Allow` does not grant anything - it means this rule has no objection. Nothing here can loosen
 * what the permission check and the role list already decided.
 */
export interface PolicyRule {
  name: string;
  conditions: PolicyCondition[];
  effect: 'Allow' | 'RequireApproval' | 'Escalate' | 'Deny';
  approverRole: string | null;
  approvalsRequired: number;
  /** Never approves. A timeout is the absence of a decision. */
  timeoutAction: 'Reject' | 'Escalate' | 'Cancel';
}

/** Every capability and the role map behind it. Readable by anyone signed in. */
export interface CapabilityAccess {
  capabilities: CapabilityPolicyRow[];
  roles: string[];
  rolePermissions: Record<string, string[]>;
  canEdit: boolean;
}

export interface CapabilityPolicyRow {
  name: string;
  description: string;
  risk: string;
  requiredPermission: string;
  requiresApproval: boolean;
  exposeViaMcp: boolean;
  /** The argument names a rule may test. */
  arguments: string[];
  enabled: boolean;
  /** Empty means no role restriction: the permission check alone governs. */
  allowedRoles: string[];
  /** Conditional rules. Always sent in full on save - a partial update cannot delete the last one. */
  rules: PolicyRule[];
  /** Counted separately because only administrators receive the rules themselves. */
  ruleCount: number;
  /** Bumped by the server on every save, and recorded against decisions made under these rules. */
  version: number;
  updatedBy: string | null;
  updatedAt: string | null;
  /** False when nothing has been stored - the row is showing defaults, not a decision. */
  configured: boolean;
}

/** A workflow the caller may start, read from the registry rather than listed in the UI. */
export interface WorkflowDefinition {
  name: string;
  description: string;
  requiredPermission: string;
  supportsHumanApproval: boolean;
  capabilities: string[];
}

/** A row in the run list. Deliberately smaller than WorkflowRun: a list is scanned, not read. */
export interface WorkflowRunSummary {
  id: string;
  workflow: string;
  status: string;
  stopReason: WorkflowStopReason;
  requestedBy: string;
  createdAt: string;
  startedAt: string | null;
  completedAt: string | null;
  /** Closed by reconciliation rather than by finishing, so completedAt is when it was noticed. */
  abandoned: boolean;
  stepCount: number;
  toolCallCount: number;
  input: string;
  error: string | null;
}
