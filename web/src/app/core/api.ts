import { HttpClient, HttpErrorResponse, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { AppConfig } from './app-config';
import {
  AskResponse,
  DocumentOption,
  EvalCase,
  EvalCaseStatus,
  FeedbackRequest,
  FeedbackResponse,
  Me,
  PolicyDocument,
} from './models';

@Injectable({ providedIn: 'root' })
export class Api {
  private readonly http = inject(HttpClient);
  private readonly config = inject(AppConfig);

  private url(path: string): string {
    return `${this.config.apiBaseUrl()}${path}`;
  }

  me(): Observable<Me> {
    return this.http.get<Me>(this.url('/api/me'));
  }

  ask(question: string): Observable<AskResponse> {
    return this.http.post<AskResponse>(this.url('/api/chat/ask'), { question });
  }

  feedback(request: FeedbackRequest): Observable<FeedbackResponse> {
    return this.http.post<FeedbackResponse>(this.url('/api/feedback'), request);
  }

  documentOptions(): Observable<DocumentOption[]> {
    return this.http.get<DocumentOption[]>(this.url('/api/documents/options'));
  }

  documents(): Observable<PolicyDocument[]> {
    return this.http.get<PolicyDocument[]>(this.url('/api/documents'));
  }

  upload(file: File, title: string): Observable<PolicyDocument> {
    const form = new FormData();
    form.append('file', file, file.name);
    if (title.trim()) {
      form.append('title', title.trim());
    }
    return this.http.post<PolicyDocument>(this.url('/api/documents'), form);
  }

  reindex(id: string): Observable<PolicyDocument> {
    return this.http.post<PolicyDocument>(this.url(`/api/documents/${id}/reindex`), {});
  }

  deleteDocument(id: string): Observable<void> {
    return this.http.delete<void>(this.url(`/api/documents/${id}`));
  }

  evalCases(status: EvalCaseStatus | null): Observable<EvalCase[]> {
    const params = status ? new HttpParams().set('status', status) : undefined;
    return this.http.get<EvalCase[]>(this.url('/api/eval/cases'), { params });
  }

  reviewCase(id: string, body: { status: EvalCaseStatus; expectedSources?: string[] }): Observable<EvalCase> {
    return this.http.put<EvalCase>(this.url(`/api/eval/cases/${id}`), body);
  }

  exportApproved(): Observable<string> {
    return this.http.get(this.url('/api/eval/cases/export'), { responseType: 'text' });
  }
}

/** Human-readable message from an API error (ProblemDetails / validation problem / 429). */
export function describeError(error: unknown): string {
  if (!(error instanceof HttpErrorResponse)) {
    return 'Something went wrong.';
  }

  if (error.status === 0) {
    return 'The API is not reachable. Is it running?';
  }

  if (error.status === 429) {
    const retry = error.headers.get('Retry-After');
    return `Too many questions in a short time. Try again in ${retry ?? 'a few'} seconds.`;
  }

  const body = error.error as { title?: string; detail?: string; errors?: Record<string, string[]> } | null;
  const validation = body?.errors ? Object.values(body.errors).flat().join(' ') : null;
  return validation || body?.detail || body?.title || `Request failed (${error.status}).`;
}
