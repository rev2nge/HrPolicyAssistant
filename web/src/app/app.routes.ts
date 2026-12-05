import { inject } from '@angular/core';
import { Routes } from '@angular/router';
import { Session } from './core/session';

const hrAdminOnly = () => inject(Session).isHrAdmin();

export const routes: Routes = [
  { path: '', pathMatch: 'full', redirectTo: 'ask' },
  {
    path: 'ask',
    title: 'Ask HR · HR Policy Assistant',
    loadComponent: () => import('./features/chat/chat-page').then((m) => m.ChatPage),
  },
  {
    path: 'documents',
    title: 'Documents · HR Policy Assistant',
    canMatch: [hrAdminOnly],
    loadComponent: () => import('./features/documents/documents-page').then((m) => m.DocumentsPage),
  },
  {
    path: 'review',
    title: 'Eval review · HR Policy Assistant',
    canMatch: [hrAdminOnly],
    loadComponent: () => import('./features/review/eval-review-page').then((m) => m.EvalReviewPage),
  },
  { path: '**', redirectTo: 'ask' },
];
