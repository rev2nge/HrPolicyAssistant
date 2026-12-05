import { DatePipe } from '@angular/common';
import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { Api, describeError } from '../../core/api';
import { DocumentOption, EvalCase, EvalCaseStatus } from '../../core/models';

/**
 * Human-in-the-loop for the eval set: 👍/👎 feedback lands here as candidates;
 * only approved cases are exported to the eval runner.
 */
@Component({
  selector: 'app-eval-review-page',
  imports: [DatePipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './eval-review-page.html',
  styleUrl: './eval-review-page.css',
})
export class EvalReviewPage implements OnInit {
  private readonly api = inject(Api);

  protected readonly filters: { value: EvalCaseStatus | null; label: string }[] = [
    { value: 'needsLabel', label: 'Needs label' },
    { value: 'pendingReview', label: 'Pending review' },
    { value: 'approved', label: 'Approved' },
    { value: 'rejected', label: 'Rejected' },
    { value: null, label: 'All' },
  ];

  protected readonly status = signal<EvalCaseStatus | null>('pendingReview');
  protected readonly cases = signal<EvalCase[]>([]);
  protected readonly documents = signal<DocumentOption[]>([]);
  protected readonly error = signal<string | null>(null);
  /** Per-case document selection while labelling. */
  protected readonly selection = signal<Record<string, string[]>>({});

  private readonly titles = computed(() => new Map(this.documents().map((d) => [d.id, d.title])));

  ngOnInit(): void {
    this.api.documentOptions().subscribe({ next: (docs) => this.documents.set(docs) });
    this.load();
  }

  protected setFilter(value: EvalCaseStatus | null): void {
    this.status.set(value);
    this.load();
  }

  protected load(): void {
    this.api.evalCases(this.status()).subscribe({
      next: (cases) => {
        this.cases.set(cases);
        this.selection.set(Object.fromEntries(cases.map((c) => [c.id, [...c.expectedSources]])));
        this.error.set(null);
      },
      error: (err) => this.error.set(describeError(err)),
    });
  }

  protected sourceLabels(evalCase: EvalCase): string {
    return evalCase.expectedSources.map((s) => this.titles().get(s) ?? s).join(', ') || '—';
  }

  protected isSelected(caseId: string, docId: string): boolean {
    return (this.selection()[caseId] ?? []).includes(docId);
  }

  protected toggle(caseId: string, docId: string, checked: boolean): void {
    this.selection.update((current) => {
      const set = new Set(current[caseId] ?? []);
      if (checked) {
        set.add(docId);
      } else {
        set.delete(docId);
      }
      return { ...current, [caseId]: [...set] };
    });
  }

  protected review(evalCase: EvalCase, status: EvalCaseStatus): void {
    const expectedSources = this.selection()[evalCase.id] ?? evalCase.expectedSources;
    this.api.reviewCase(evalCase.id, { status, expectedSources }).subscribe({
      next: () => this.load(),
      error: (err) => this.error.set(describeError(err)),
    });
  }

  protected exportJsonl(): void {
    this.api.exportApproved().subscribe({
      next: (text) => {
        const url = URL.createObjectURL(new Blob([text], { type: 'application/x-ndjson' }));
        const link = document.createElement('a');
        link.href = url;
        link.download = 'approved-feedback-cases.jsonl';
        link.click();
        URL.revokeObjectURL(url);
      },
      error: (err) => this.error.set(describeError(err)),
    });
  }
}
