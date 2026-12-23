import { Component, ElementRef, inject, signal, viewChild } from '@angular/core';
import { Router } from '@angular/router';
import { finalize } from 'rxjs';
import { backendMessage } from '../core/api';
import { AuthService } from '../core/auth.service';

/** RF-F1: ingreso solo con el nombre de usuario. */
@Component({
  selector: 'app-login',
  template: `
    <main class="login-page">
      <section class="card login-card" aria-labelledby="login-title">
        <p class="brand brand--large">ProntoPago</p>
        <h1 id="login-title">Ingreso</h1>

        <div aria-live="assertive" aria-atomic="true">
          @if (error()) {
            <div class="banner banner--error" role="alert">{{ error() }}</div>
          }
        </div>

        <form (submit)="submit($event)" novalidate [attr.aria-busy]="loading()">
          <div class="field">
            <label for="username">Username</label>
            <input
              #usernameInput
              id="username"
              name="username"
              type="text"
              autocomplete="username"
              autocapitalize="none"
              spellcheck="false"
              required
              [value]="username()"
              (input)="username.set(usernameInput.value)"
              [attr.aria-invalid]="error() ? true : null"
            />
          </div>
          <button type="submit" class="btn btn--primary btn--block" [disabled]="loading()">
            {{ loading() ? 'Ingresando…' : 'Ingresar' }}
          </button>
        </form>
      </section>
    </main>
  `,
})
export class Login {
  private readonly auth = inject(AuthService);
  private readonly router = inject(Router);
  private readonly input = viewChild.required<ElementRef<HTMLInputElement>>('usernameInput');

  protected readonly username = signal('');
  protected readonly loading = signal(false);
  protected readonly error = signal<string | null>(null);

  protected submit(event: Event): void {
    event.preventDefault();
    if (this.loading()) return;

    this.loading.set(true);
    this.error.set(null);

    // El backend decide si el usuario es valido; el frontend solo muestra su respuesta.
    this.auth
      .signIn(this.username())
      .pipe(finalize(() => this.loading.set(false)))
      .subscribe({
        next: () => void this.router.navigateByUrl('/'),
        error: (err: unknown) => {
          this.error.set(backendMessage(err));
          this.input().nativeElement.focus();
        },
      });
  }
}
