import { ChangeDetectionStrategy, Component, ElementRef, OnInit, inject, signal, viewChild } from '@angular/core';
import { Api, describeError } from '../../core/api';
import { ChatTurn, DocumentOption } from '../../core/models';
import { AnswerCard } from './answer-card';

@Component({
  selector: 'app-chat-page',
  imports: [AnswerCard],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './chat-page.html',
  styleUrl: './chat-page.css',
})
export class ChatPage implements OnInit {
  private readonly api = inject(Api);
  private readonly input = viewChild.required<ElementRef<HTMLTextAreaElement>>('questionInput');
  private nextId = 1;

  protected readonly question = signal('');
  protected readonly turns = signal<ChatTurn[]>([]);
  protected readonly busy = signal(false);
  protected readonly documents = signal<DocumentOption[]>([]);

  protected readonly suggestions = [
    'How many vacation days do I get per year?',
    'Can I work from another country for two weeks?',
    'What is the hotel limit on a business trip?',
    'Сколько длится испытательный срок?',
  ];

  ngOnInit(): void {
    // Titles for the "which policy should have been used?" part of 👎 feedback.
    this.api.documentOptions().subscribe({ next: (docs) => this.documents.set(docs), error: () => this.documents.set([]) });
  }

  protected onKeydown(event: KeyboardEvent): void {
    if (event.key === 'Enter' && !event.shiftKey) {
      event.preventDefault();
      this.submit();
    }
  }

  protected ask(text: string): void {
    this.question.set(text);
    this.submit();
  }

  protected submit(): void {
    const question = this.question().trim();
    if (!question || this.busy()) {
      return;
    }

    const turn: ChatTurn = { id: this.nextId++, question, state: 'loading' };
    this.turns.update((turns) => [turn, ...turns]);
    this.question.set('');
    this.busy.set(true);

    this.api.ask(question).subscribe({
      next: (response) => this.patch(turn.id, { state: 'done', response }),
      error: (err) => this.patch(turn.id, { state: 'error', error: describeError(err) }),
      complete: () => {
        this.busy.set(false);
        this.input().nativeElement.focus();
      },
    });
  }

  private patch(id: number, changes: Partial<ChatTurn>): void {
    this.turns.update((turns) => turns.map((t) => (t.id === id ? { ...t, ...changes } : t)));
    if (changes.state === 'error') {
      this.busy.set(false);
    }
  }
}
