import { HttpClient } from '@angular/common/http';
import { Injectable, computed, inject, signal } from '@angular/core';
import { Router } from '@angular/router';
import { Observable, map } from 'rxjs';
import { SignInResponse } from './api';

export type UserRole = 'SUPPLIER' | 'OPERATOR';

/** Datos del usuario tal como vienen en los claims del token que emite el backend. */
export interface SessionUser {
  username: string;
  name: string;
  role: UserRole;
}

const TOKEN_KEY = 'prontopago.token';

interface TokenClaims {
  sub?: string;
  name?: string;
  role?: string;
  exp?: number;
}

/** Lee el payload del JWT (sin validar la firma: eso lo hace el backend en cada solicitud). */
function decodeClaims(token: string): TokenClaims | null {
  try {
    const payload = token.split('.')[1];
    if (!payload) return null;
    const base64 = payload.replace(/-/g, '+').replace(/_/g, '/');
    const json = decodeURIComponent(
      Array.from(atob(base64), (c) => '%' + c.charCodeAt(0).toString(16).padStart(2, '0')).join(''),
    );
    return JSON.parse(json) as TokenClaims;
  } catch {
    return null;
  }
}

function toUser(token: string | null): SessionUser | null {
  if (!token) return null;
  const claims = decodeClaims(token);
  if (!claims?.sub || (claims.role !== 'SUPPLIER' && claims.role !== 'OPERATOR')) return null;
  if (typeof claims.exp === 'number' && claims.exp * 1000 <= Date.now()) return null;
  return { username: claims.sub, name: claims.name ?? claims.sub, role: claims.role };
}

@Injectable({ providedIn: 'root' })
export class AuthService {
  private readonly http = inject(HttpClient);
  private readonly router = inject(Router);

  private readonly tokenSignal = signal<string | null>(localStorage.getItem(TOKEN_KEY));

  readonly token = this.tokenSignal.asReadonly();
  readonly user = computed(() => toUser(this.tokenSignal()));

  /** true si hay un token presente y vigente. */
  isAuthenticated(): boolean {
    const user = this.user();
    if (!user && this.tokenSignal()) this.clear(); // token vencido o corrupto
    return user !== null;
  }

  signIn(username: string): Observable<void> {
    return this.http.post<SignInResponse>('/signin', { username }).pipe(
      map(({ token }) => {
        localStorage.setItem(TOKEN_KEY, token);
        this.tokenSignal.set(token);
      }),
    );
  }

  signOut(): void {
    this.clear();
    void this.router.navigateByUrl('/ingreso');
  }

  private clear(): void {
    localStorage.removeItem(TOKEN_KEY);
    this.tokenSignal.set(null);
  }
}
