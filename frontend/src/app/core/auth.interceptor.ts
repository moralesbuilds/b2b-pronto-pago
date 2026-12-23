import { HttpErrorResponse, HttpInterceptorFn } from '@angular/common/http';
import { inject } from '@angular/core';
import { catchError, throwError } from 'rxjs';
import { AuthService } from './auth.service';

/** Agrega el token a las solicitudes y cierra la sesion si el backend responde 401. */
export const authInterceptor: HttpInterceptorFn = (req, next) => {
  const auth = inject(AuthService);
  const token = auth.token();
  const isSignIn = req.url.endsWith('/signin');

  const request =
    token && !isSignIn ? req.clone({ setHeaders: { Authorization: `Bearer ${token}` } }) : req;

  return next(request).pipe(
    catchError((error: unknown) => {
      if (!isSignIn && error instanceof HttpErrorResponse && error.status === 401) {
        auth.signOut();
      }
      return throwError(() => error);
    }),
  );
};
