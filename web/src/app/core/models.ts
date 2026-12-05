// Mirrors of the API contracts (camelCase JSON, enums as camelCase strings).

export interface Citation {
  number: number;
  documentId: string;
  title: string;
  fileName: string;
  pageStart: number;
  pageEnd: number;
  section: string | null;
  snippet: string;
}

export interface AskResponse {
  answerId: string;
  answer: string;
  citations: Citation[];
  found: boolean;
  grounded: boolean;
  inputTokens: number;
  outputTokens: number;
  latencyMs: number;
}

export type Rating = 'up' | 'down';

export interface FeedbackRequest {
  answerId: string;
  rating: Rating;
  comment?: string | null;
  correctedAnswer?: string | null;
  suggestedDocumentIds?: string[];
}

export interface FeedbackResponse {
  feedbackId: string;
  evalCaseId: string | null;
  evalCaseStatus: string | null;
}

export type DocumentStatus = 'uploaded' | 'processing' | 'indexed' | 'failed';

export interface PolicyDocument {
  id: string;
  title: string;
  fileName: string;
  status: DocumentStatus;
  sizeBytes: number;
  pageCount: number | null;
  chunkCount: number | null;
  error: string | null;
  createdAt: string;
  processedAt: string | null;
}

export interface DocumentOption {
  id: string;
  title: string;
}

export type EvalCaseStatus = 'needsLabel' | 'pendingReview' | 'approved' | 'rejected';
export type EvalCaseOrigin = 'seed' | 'feedbackPositive' | 'feedbackCorrection';

export interface EvalCase {
  id: string;
  question: string;
  expectedSources: string[];
  referenceAnswer: string | null;
  origin: EvalCaseOrigin;
  status: EvalCaseStatus;
  createdAt: string;
  reviewedAt: string | null;
}

export interface Me {
  tenantId: string;
  isHrAdmin: boolean;
}

export interface ChatTurn {
  id: number;
  question: string;
  state: 'loading' | 'done' | 'error';
  response?: AskResponse;
  error?: string;
}
