import { DatePipe, DecimalPipe } from '@angular/common';
import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, computed, inject, signal } from '@angular/core';
import { Api, describeError } from '../../core/api';
import { DocumentStatus, PolicyDocument } from '../../core/models';

@Component({
  selector: 'app-documents-page',
  imports: [DatePipe, DecimalPipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './documents-page.html',
  styleUrl: './documents-page.css',
})
export class DocumentsPage implements OnInit {
  private readonly api = inject(Api);
  private pollHandle: ReturnType<typeof setInterval> | null = null;

  protected readonly documents = signal<PolicyDocument[]>([]);
  protected readonly loading = signal(true);
  protected readonly error = signal<string | null>(null);

  protected readonly file = signal<File | null>(null);
  protected readonly title = signal('');
  protected readonly uploading = signal(false);
  protected readonly uploadError = signal<string | null>(null);

  /** Poll only while something is still being ingested. */
  protected readonly inFlight = computed(() =>
    this.documents().some((d) => d.status === 'uploaded' || d.status === 'processing'),
  );

  constructor() {
    inject(DestroyRef).onDestroy(() => this.stopPolling());
  }

  ngOnInit(): void {
    this.refresh();
  }

  protected refresh(): void {
    this.api.documents().subscribe({
      next: (docs) => {
        this.documents.set(docs);
        this.loading.set(false);
        this.error.set(null);
        if (this.inFlight()) {
          this.startPolling();
        } else {
          this.stopPolling();
        }
      },
      error: (err) => {
        this.loading.set(false);
        this.error.set(describeError(err));
        this.stopPolling();
      },
    });
  }

  protected pickFile(event: Event): void {
    const file = (event.target as HTMLInputElement).files?.[0] ?? null;
    this.file.set(file);
    this.uploadError.set(null);
    if (file && !this.title()) {
      this.title.set(file.name.replace(/\.pdf$/i, '').replace(/[-_]+/g, ' '));
    }
  }

  protected upload(form: HTMLFormElement): void {
    const file = this.file();
    if (!file) {
      return;
    }

    this.uploading.set(true);
    this.uploadError.set(null);
    this.api.upload(file, this.title()).subscribe({
      next: () => {
        this.uploading.set(false);
        this.file.set(null);
        this.title.set('');
        form.reset();
        this.refresh();
      },
      error: (err) => {
        this.uploading.set(false);
        this.uploadError.set(describeError(err));
      },
    });
  }

  protected reindex(doc: PolicyDocument): void {
    this.api.reindex(doc.id).subscribe({ next: () => this.refresh(), error: (err) => this.error.set(describeError(err)) });
  }

  protected remove(doc: PolicyDocument): void {
    if (!confirm(`Delete "${doc.title}"? It will be removed from search immediately.`)) {
      return;
    }

    this.api.deleteDocument(doc.id).subscribe({ next: () => this.refresh(), error: (err) => this.error.set(describeError(err)) });
  }

  protected badge(status: DocumentStatus): string {
    return { indexed: 'ok', failed: 'danger', processing: 'info', uploaded: 'warn' }[status];
  }

  private startPolling(): void {
    this.pollHandle ??= setInterval(() => this.refresh(), 3000);
  }

  private stopPolling(): void {
    if (this.pollHandle) {
      clearInterval(this.pollHandle);
      this.pollHandle = null;
    }
  }
}
