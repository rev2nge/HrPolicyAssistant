import { HttpInterceptorFn } from '@angular/common/http';
import { inject } from '@angular/core';
import { AppConfig } from './app-config';
import { Session } from './session';

/**
 * Dev mode: attaches the identity headers understood by the API's DevHeaders scheme.
 * Production: replace with MSAL (MsalInterceptor) to attach an Entra ID access token —
 * the API then reads tenant/user/roles from the token's tid/oid/roles claims.
 */
export const authInterceptor: HttpInterceptorFn = (req, next) => {
  const config = inject(AppConfig);
  if (config.authMode() !== 'dev') {
    return next(req);
  }

  const identity = inject(Session).identity();
  return next(
    req.clone({
      setHeaders: {
        'X-Dev-Tenant': identity.tenant,
        'X-Dev-User': identity.user,
        'X-Dev-Roles': identity.hrAdmin ? 'HrAdmin' : '',
      },
    }),
  );
};
