import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { Router, RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { AppConfig } from './core/app-config';
import { Session } from './core/session';

@Component({
  selector: 'app-root',
  imports: [RouterOutlet, RouterLink, RouterLinkActive],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <header class="topbar">
      <a class="brand" routerLink="/ask">
        <img class="logo" src="favicon.svg" alt="" width="30" height="30">
        <span>HR Policy Assistant</span>
      </a>

      <nav aria-label="Main">
        <a routerLink="/ask" routerLinkActive="active">Ask</a>
        @if (session.isHrAdmin()) {
          <a routerLink="/documents" routerLinkActive="active">Documents</a>
          <a routerLink="/review" routerLinkActive="active">Eval review</a>
        }
      </nav>

      @if (config.authMode() === 'dev') {
        <div class="identity" title="Development identity — sent as X-Dev-* headers">
          <span class="badge">dev auth</span>
          <label>
            <span class="sr-only">Tenant</span>
            <select (change)="setTenant($event)">
              @for (t of session.tenants; track t) {
                <option [value]="t" [selected]="t === session.identity().tenant">{{ t }}</option>
              }
            </select>
          </label>
          <label>
            <span class="sr-only">User</span>
            <input class="user" [value]="session.identity().user" (change)="setUser($event)" />
          </label>
          <label class="check">
            <input type="checkbox" [checked]="session.identity().hrAdmin" (change)="setAdmin($event)" />
            HR admin
          </label>
        </div>
      }
    </header>

    <main>
      <router-outlet />
    </main>
  `,
  styles: `
    .topbar {
      display: flex; align-items: center; gap: 24px; flex-wrap: wrap;
      padding: 12px 24px; background: var(--surface); border-bottom: 1px solid var(--border);
      position: sticky; top: 0; z-index: 10;
    }
    .brand { display: flex; align-items: center; gap: 10px; font-weight: 650; color: var(--text); text-decoration: none; }
    .logo { width: 30px; height: 30px; display: block; }
    nav { display: flex; gap: 4px; }
    nav a { padding: 6px 12px; border-radius: 6px; color: var(--muted); text-decoration: none; font-weight: 500; }
    nav a:hover { background: var(--hover); color: var(--text); }
    nav a.active { background: var(--accent-soft); color: var(--accent-strong); }
    .identity { margin-left: auto; display: flex; align-items: center; gap: 8px; font-size: 13px; color: var(--muted); }
    .identity select, .identity input.user { font-size: 13px; padding: 4px 6px; }
    .identity input.user { width: 90px; }
    .check { display: flex; align-items: center; gap: 4px; }
    main { max-width: 980px; margin: 0 auto; padding: 24px; }
  `,
})
export class App {
  protected readonly session = inject(Session);
  protected readonly config = inject(AppConfig);
  private readonly router = inject(Router);

  protected setTenant(event: Event): void {
    this.session.update({ tenant: (event.target as HTMLSelectElement).value });
    // Reload the current page's data under the new tenant.
    void this.router.navigateByUrl('/ask');
  }

  protected setUser(event: Event): void {
    const user = (event.target as HTMLInputElement).value.trim();
    if (user) {
      this.session.update({ user });
    }
  }

  protected setAdmin(event: Event): void {
    this.session.update({ hrAdmin: (event.target as HTMLInputElement).checked });
    if (!this.session.isHrAdmin()) {
      void this.router.navigateByUrl('/ask');
    }
  }
}
