import { Injectable, computed, effect, signal } from '@angular/core';

export interface DevIdentity {
  tenant: string;
  user: string;
  hrAdmin: boolean;
}

const STORAGE_KEY = 'hr-assistant.dev-identity';
const DEFAULT_IDENTITY: DevIdentity = { tenant: 'northwind', user: 'alice', hrAdmin: true };

/**
 * Development identity (tenant / user / role) used by the API's DevHeaders auth scheme.
 * Switching the tenant here is the easiest way to see tenant isolation working:
 * documents uploaded for "northwind" are invisible to "contoso".
 */
@Injectable({ providedIn: 'root' })
export class Session {
  readonly tenants = ['northwind', 'contoso'];

  readonly identity = signal<DevIdentity>(this.restore());
  readonly isHrAdmin = computed(() => this.identity().hrAdmin);

  constructor() {
    effect(() => {
      try {
        localStorage.setItem(STORAGE_KEY, JSON.stringify(this.identity()));
      } catch {
        // storage can be unavailable (private mode) — identity simply isn't remembered
      }
    });
  }

  update(patch: Partial<DevIdentity>): void {
    this.identity.update((current) => ({ ...current, ...patch }));
  }

  private restore(): DevIdentity {
    try {
      const raw = localStorage.getItem(STORAGE_KEY);
      return raw ? { ...DEFAULT_IDENTITY, ...JSON.parse(raw) } : DEFAULT_IDENTITY;
    } catch {
      return DEFAULT_IDENTITY;
    }
  }
}
