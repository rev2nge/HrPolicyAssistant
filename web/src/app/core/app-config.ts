import { Injectable, signal } from '@angular/core';

export interface RuntimeConfig {
  /** Empty = same origin (dev proxy). In Azure: the Container Apps URL of the API. */
  apiBaseUrl: string;
  /** 'dev' sends X-Dev-* headers; 'entra' would use MSAL (see README → next steps). */
  authMode: 'dev' | 'entra';
}

/**
 * Loaded from /config.json at startup (provideAppInitializer), so the same build artifact
 * can be deployed to any environment — no rebuild per environment.
 */
@Injectable({ providedIn: 'root' })
export class AppConfig {
  private readonly config = signal<RuntimeConfig>({ apiBaseUrl: '', authMode: 'dev' });

  readonly apiBaseUrl = () => this.config().apiBaseUrl.replace(/\/$/, '');
  readonly authMode = () => this.config().authMode;

  async load(): Promise<void> {
    try {
      const response = await fetch('/config.json', { cache: 'no-store' });
      if (response.ok) {
        this.config.set({ ...this.config(), ...(await response.json()) });
      }
    } catch {
      // keep defaults (same-origin + dev auth)
    }
  }
}
