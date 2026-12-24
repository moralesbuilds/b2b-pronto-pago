import { Component, computed, inject, signal } from '@angular/core';
import { NavigationEnd, Router, RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { filter } from 'rxjs';
import { AuthService } from '../core/auth.service';
import { ConfirmService } from '../core/confirm.service';
import { MENU } from '../core/menu';
import { QuotaService } from '../core/quota.service';
import { QuotaBar } from './quota-bar';

/** Layout de las paginas privadas: barra de titulo, menu lateral por rol y contenido. */
@Component({
  selector: 'app-layout',
  imports: [RouterOutlet, RouterLink, RouterLinkActive, QuotaBar],
  template: `
    <a class="skip-link" href="#contenido" (click)="focusMain($event)">Saltar al contenido</a>

    <div class="app-header">
      <header class="topbar">
        <div class="topbar__start">
          <button
            type="button"
            class="btn btn--ghost menu-toggle"
            aria-controls="menu-lateral"
            [attr.aria-expanded]="menuOpen()"
            (click)="menuOpen.set(!menuOpen())"
          >
            <span aria-hidden="true">☰</span>
            <span class="visually-hidden">{{ menuOpen() ? 'Cerrar menu' : 'Abrir menu' }}</span>
          </button>
          <a routerLink="/" class="brand">ProntoPago</a>
        </div>
        <div class="topbar__end">
          <span class="user-name" title="{{ user()?.username }}">{{ user()?.name }}</span>
          <button type="button" class="btn btn--secondary signout--topbar" (click)="auth.signOut()">
            Cerrar sesion
          </button>
        </div>
      </header>

      <!-- RF-F6: cupo del pagador, fijo debajo de la barra de titulo. -->
      <app-quota-bar />
    </div>

    <div class="shell">
      <nav
        id="menu-lateral"
        class="sidebar"
        [class.sidebar--open]="menuOpen()"
        aria-label="Menu principal"
      >
        <ul>
          @for (item of menu(); track item.path) {
            <li>
              <a
                [routerLink]="item.path"
                routerLinkActive="active"
                [routerLinkActiveOptions]="{ exact: item.path === '/' }"
                ariaCurrentWhenActive="page"
              >
                {{ item.label }}
              </a>
            </li>
          }
        </ul>

        <!-- En mobile el boton de cerrar sesion vive al fondo del menu (drawer). -->
        <div class="sidebar__footer">
          <button type="button" class="btn btn--secondary btn--block" (click)="auth.signOut()">
            Cerrar sesion
          </button>
        </div>
      </nav>

      <main id="contenido" class="content" tabindex="-1">
        <router-outlet />
      </main>
    </div>
  `,
})
export class Layout {
  protected readonly auth = inject(AuthService);
  protected readonly user = this.auth.user;
  protected readonly menuOpen = signal(false);
  protected readonly menu = computed(() => {
    const role = this.user()?.role;
    return role ? MENU.filter((item) => item.roles.includes(role)) : [];
  });

  constructor() {
    // RF-07 / RF-F6: ambos roles ven el cupo del pagador.
    inject(QuotaService).load();

    // RF-F4: al recargar se retoman las confirmaciones que quedaron sin respuesta.
    if (this.user()?.role === 'SUPPLIER') inject(ConfirmService).resumePending();

    // En mobile el menu se cierra al navegar.
    inject(Router)
      .events.pipe(
        filter((e) => e instanceof NavigationEnd),
        takeUntilDestroyed(),
      )
      .subscribe(() => this.menuOpen.set(false));
  }

  protected focusMain(event: Event): void {
    event.preventDefault();
    document.getElementById('contenido')?.focus();
  }
}
