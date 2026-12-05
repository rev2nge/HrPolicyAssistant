import { ChangeDetectionStrategy, Component, computed, inject, input, signal } from '@angular/core';
import { Api, describeError } from '../../core/api';
import { AskResponse, DocumentOption, Rating } from '../../core/models';
import { segmentAnswer } from './answer-segments';

type FeedbackState = 'idle' | 'editing' | 'sending' | 'sent' | 'error';

@Component({
  selector: 'app-answer-card',
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './answer-card.html',
  styleUrl: './answer-card.css',
})
export class AnswerCard {
  private readonly api = inject(Api);

  readonly response = input.required<AskResponse>();
  readonly documents = input<DocumentOption[]>([]);

  protected readonly highlighted = signal<number | null>(null);
  protected readonly rating = signal<Rating | null>(null);
  protected readonly feedbackState = signal<FeedbackState>('idle');
  protected readonly feedbackMessage = signal('');
  protected readonly comment = signal('');
  protected readonly correction = signal('');
  protected readonly suggested = signal<ReadonlySet<string>>(new Set());

  protected readonly segments = computed(() => {
    const r = this.response();
    return segmentAnswer(r.answer, new Set(r.citations.map((c) => c.number)));
  });

  protected readonly citations = computed(() => [...this.response().citations].sort((a, b) => a.number - b.number));

  protected pages(pageStart: number, pageEnd: number): string {
    return pageStart === pageEnd ? `p. ${pageStart}` : `pp. ${pageStart}–${pageEnd}`;
  }

  protected focusCitation(n: number): void {
    this.highlighted.set(n);
    document.getElementById(this.citationAnchor(n))?.scrollIntoView({ behavior: 'smooth', block: 'nearest' });
  }

  protected citationAnchor(n: number): string {
    return `cite-${this.response().answerId}-${n}`;
  }

  protected rate(rating: Rating): void {
    this.rating.set(rating);
    if (rating === 'up') {
      this.send();
    } else {
      this.feedbackState.set('editing');
    }
  }

  protected toggleSuggested(id: string, checked: boolean): void {
    this.suggested.update((current) => {
      const next = new Set(current);
      if (checked) {
        next.add(id);
      } else {
        next.delete(id);
      }
      return next;
    });
  }

  protected send(): void {
    const rating = this.rating();
    if (!rating) {
      return;
    }

    this.feedbackState.set('sending');
    this.api
      .feedback({
        answerId: this.response().answerId,
        rating,
        comment: this.comment() || null,
        correctedAnswer: this.correction() || null,
        suggestedDocumentIds: [...this.suggested()],
      })
      .subscribe({
        next: (result) => {
          this.feedbackState.set('sent');
          this.feedbackMessage.set(
            result.evalCaseId
              ? 'Thanks! Your feedback was added to the review queue for the evaluation set.'
              : 'Thanks for the feedback!',
          );
        },
        error: (err) => {
          this.feedbackState.set('error');
          this.feedbackMessage.set(describeError(err));
        },
      });
  }
}
