import { inject } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';
import { AuthService, UserRole } from './auth.service';

/** Rutas privadas: sin sesion se redirige a /ingreso. */
export const authGuard: CanActivateFn = () => {
  const auth = inject(AuthService);
  return auth.isAuthenticated() || inject(Router).createUrlTree(['/ingreso']);
};

/** /ingreso: si ya hay sesion se redirige al inicio. */
export const guestGuard: CanActivateFn = () => {
  const auth = inject(AuthService);
  return !auth.isAuthenticated() || inject(Router).createUrlTree(['/']);
};

/** Restringe una ruta a ciertos roles; los demas vuelven al inicio. */
export function roleGuard(...roles: UserRole[]): CanActivateFn {
  return () => {
    const role = inject(AuthService).user()?.role;
    return (role !== undefined && roles.includes(role)) || inject(Router).createUrlTree(['/']);
  };
}
