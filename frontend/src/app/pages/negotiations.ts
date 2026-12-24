import { CurrencyPipe } from '@angular/common';
import { HttpClient } from '@angular/common/http';
import { Component, DestroyRef, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed, toObservable } from '@angular/core/rxjs-interop';
import { RouterLink } from '@angular/router';
import { Subject, catchError, exhaustMap, finalize, map, merge, of, switchMap, timer } from 'rxjs';
import {
  NegotiationItem,
  NegotiationListResponse,
  NegotiationStatus,
  backendMessage,
} from '../core/api';
import { AuthService } from '../core/auth.service';
import { ConfirmService } from '../core/confirm.service';
import { RecoveryAction, RecoveryService } from '../core/recovery.service';
import {
  ALL_STATUSES,
  POLL_INTERVAL_MS,
  businessDateTime,
  isNegotiationStatus,
  statusBadgeClass,
  statusLabel,
} from '../core/negotiations';

export const PAGE_SIZES = [20, 30, 50, 100] as const;

interface Query {
  page: number;
  pageSize: number;
  /** RF-08: estado mostrado por el que se filtra; null = todos. */
  status: NegotiationStatus | null;
}

type Result = { ok: true; res: NegotiationListResponse } | { ok: false; message: string };

/** Resultado de la ultima accion (confirmar, reintentar o cerrar) hecha desde la lista. */
interface Notice {
  ok: boolean;
  message: string;
}

/**
 * RF-F5: lista paginada de negociaciones. Un proveedor ve las suyas y un operador las de todos (lo decide el
 * backend, RN-19). Se consulta cada {@link POLL_INTERVAL_MS} ms para reflejar los cambios de estado sin recargar.
 * RF-F4: un proveedor confirma desde aqui una negociacion en QUOTED.
 * RF-08: un operador filtra por estado; el backend filtra antes de paginar.
 * RF-09: un operador reintenta el desembolso o cierra una negociacion en DISBURSEMENT_FAILED.
 */
@Component({
  selector: 'app-negotiations',
  imports: [CurrencyPipe, RouterLink],
  template: `
    <h1>Negociaciones</h1>

    <div aria-live="polite" aria-atomic="true" class="visually-hidden">{{ announcement() }}</div>

    @if (notice(); as n) {
      @if (n.ok) {
        <div class="banner banner--success">{{ n.message }}</div>
      } @else {
        <div class="banner banner--error" role="alert">{{ n.message }}</div>
      }
    }

    @if (error()) {
      <div class="banner banner--error" role="alert">
        <span>{{ error() }}</span>
        @if (response()) {
          <span>Se reintentará automáticamente.</span>
        }
      </div>
    }

    @if (isOperator()) {
      <div class="list-filter">
        <label for="status-filter">Estado</label>
        <select id="status-filter" (change)="changeStatus($event)">
          <option value="" [selected]="query().status === null">Todos</option>
          @for (status of statuses; track status) {
            <option [value]="status" [selected]="status === query().status">
              {{ statusName(status) }}
            </option>
          }
        </select>
      </div>
    }

    @if (response(); as res) {
      @if (res.totalItems === 0) {
        <p class="muted">
          @if (query().status; as status) {
            No hay negociaciones en estado {{ statusName(status) }}.
          } @else {
            No hay negociaciones registradas.
          }
        </p>
      } @else {
        <div class="table-wrap" [attr.aria-busy]="loading()">
          <table class="table table--stacked">
            <caption class="visually-hidden">
              Negociaciones, de la cotización más reciente a la más antigua. Montos en USD.
            </caption>
            <thead>
              <tr>
                <th scope="col">Id</th>
                @if (isOperator()) {
                  <th scope="col">Proveedor</th>
                }
                <th scope="col">Estado</th>
                <th scope="col">Fecha valor</th>
                <th scope="col" class="num">Valor total</th>
                <th scope="col" class="num">Descuento total</th>
                <th scope="col" class="num">Comisión total</th>
                <th scope="col" class="num">Neto a recibir</th>
                <th scope="col">Fecha cotización</th>
                <th scope="col">Fecha expiración</th>
                <th scope="col" class="col-actions">
                  <span class="visually-hidden">Acciones</span>
                </th>
              </tr>
            </thead>
            <tbody>
              @for (item of res.items; track item.id) {
                <tr>
                  <th scope="row" data-label="Id">#{{ item.id }}</th>
                  @if (isOperator()) {
                    <td data-label="Proveedor" class="cell-wrap">{{ item.supplier }}</td>
                  }
                  <td data-label="Estado">
                    <span [class]="badgeClass(item)">{{ label(item) }}</span>
                  </td>
                  <td data-label="Fecha valor">{{ item.valueDate }}</td>
                  <td class="num" data-label="Valor total">
                    {{ item.totalAmount | currency: 'USD' : 'symbol' : '1.2-2' }}
                  </td>
                  <td class="num" data-label="Descuento total">
                    {{ item.totalDiscount | currency: 'USD' : 'symbol' : '1.2-2' }}
                  </td>
                  <td class="num" data-label="Comisión total">
                    {{ item.totalCommission | currency: 'USD' : 'symbol' : '1.2-2' }}
                  </td>
                  <td class="num" data-label="Neto a recibir">
                    <strong>{{ item.totalNet | currency: 'USD' : 'symbol' : '1.2-2' }}</strong>
                  </td>
                  <td data-label="Fecha cotización">{{ dateTime(item.quotedAt) }}</td>
                  <td data-label="Fecha expiración">{{ dateTime(item.expiresAt) }}</td>
                  <td class="col-actions">
                    <div class="row-actions">
                      @if (canConfirm(item)) {
                        <button
                          type="button"
                          class="btn btn--primary btn--small"
                          [disabled]="isConfirming(item)"
                          [attr.aria-label]="
                            (isConfirming(item)
                              ? 'Confirmando la negociación '
                              : 'Confirmar la negociación ') + item.id
                          "
                          (click)="confirm(item)"
                        >
                          {{ isConfirming(item) ? 'Confirmando…' : 'Confirmar' }}
                        </button>
                      }
                      @if (canRecover(item)) {
                        <button
                          type="button"
                          class="btn btn--primary btn--small"
                          [disabled]="isRecovering(item)"
                          [attr.aria-label]="'Reintentar el desembolso de la negociación ' + item.id"
                          (click)="recover('retry', item)"
                        >
                          {{ runningAction(item) === 'retry' ? 'Reintentando…' : 'Reintentar' }}
                        </button>
                        <button
                          type="button"
                          class="btn btn--danger btn--small"
                          [disabled]="isRecovering(item)"
                          [attr.aria-label]="'Cerrar la negociación ' + item.id"
                          (click)="recover('close', item)"
                        >
                          {{ runningAction(item) === 'close' ? 'Cerrando…' : 'Cerrar' }}
                        </button>
                      }
                      <a
                        class="btn btn--secondary btn--small"
                        [routerLink]="['/negociaciones', item.id]"
                        [attr.aria-label]="'Ver detalle de la negociación ' + item.id"
                      >
                        Ver detalle
                      </a>
                    </div>
                  </td>
                </tr>
              }
            </tbody>
          </table>
        </div>

        <nav class="pagination" aria-label="Paginación de negociaciones">
          <div class="pagination__size">
            <label for="page-size">Por página</label>
            <select id="page-size" [value]="query().pageSize" (change)="changePageSize($event)">
              @for (size of pageSizes; track size) {
                <option [value]="size" [selected]="size === query().pageSize">{{ size }}</option>
              }
            </select>
          </div>
          <p class="pagination__info">
            Página {{ query().page }} de {{ res.totalPages || 1 }} · {{ res.totalItems }}
            {{ res.totalItems === 1 ? 'negociación' : 'negociaciones' }}
          </p>
          <div class="pagination__buttons">
            <button
              type="button"
              class="btn btn--secondary"
              [disabled]="query().page <= 1"
              (click)="goTo(query().page - 1)"
            >
              Anterior
            </button>
            <button
              type="button"
              class="btn btn--secondary"
              [disabled]="query().page >= res.totalPages"
              (click)="goTo(query().page + 1)"
            >
              Siguiente
            </button>
          </div>
        </nav>
      }
    } @else if (!error()) {
      <p class="muted" role="status">Cargando negociaciones…</p>
    }
  `,
})
export class Negotiations {
  private readonly http = inject(HttpClient);
  private readonly auth = inject(AuthService);
  private readonly confirmations = inject(ConfirmService);
  private readonly recovery = inject(RecoveryService);
  /** Accion en curso por negociacion, para el texto del boton. */
  private readonly running = signal<ReadonlyMap<number, RecoveryAction>>(new Map());
  private readonly destroyRef = inject(DestroyRef);
  /** Pide una consulta inmediata (tras confirmar) sin esperar el siguiente intervalo. */
  private readonly refresh$ = new Subject<void>();

  protected readonly pageSizes = PAGE_SIZES;
  protected readonly statuses = ALL_STATUSES;
  protected readonly isOperator = computed(() => this.auth.user()?.role === 'OPERATOR');
  /** RF-F4: solo un proveedor confirma (RN-13). */
  protected readonly isSupplier = computed(() => this.auth.user()?.role === 'SUPPLIER');
  protected readonly notice = signal<Notice | null>(null);

  protected readonly query = signal<Query>({ page: 1, pageSize: PAGE_SIZES[0], status: null });
  protected readonly response = signal<NegotiationListResponse | null>(null);
  protected readonly error = signal<string | null>(null);
  /** true mientras se espera la primera respuesta de la pagina pedida. */
  protected readonly loading = signal(true);

  protected readonly announcement = computed(() => {
    if (this.confirmations.pending().size > 0 && this.isSupplier())
      return 'Confirmando la negociación';
    if (this.recovery.pending().size > 0 && this.isOperator()) return 'Procesando la negociación';
    const notice = this.notice();
    if (notice?.ok) return notice.message;
    const res = this.response();
    if (this.loading() && !res) return 'Cargando negociaciones';
    if (!res || this.loading()) return '';
    return `Página ${this.query().page} de ${res.totalPages || 1}. ${res.totalItems} negociaciones.`;
  });

  constructor() {
    toObservable(this.query)
      .pipe(
        switchMap((q) => {
          this.loading.set(true);
          // exhaustMap: si una consulta tarda mas que el intervalo, no se encima otra.
          return merge(timer(0, POLL_INTERVAL_MS), this.refresh$).pipe(
            exhaustMap(() => this.fetch(q)),
          );
        }),
        takeUntilDestroyed(),
      )
      .subscribe((result) => {
        this.loading.set(false);
        if (result.ok) {
          this.response.set(result.res);
          this.error.set(null);
        } else {
          this.error.set(result.message);
        }
      });
  }

  private fetch(q: Query) {
    return this.http
      .get<NegotiationListResponse>('/negotiations', {
        params: { page: q.page, pageSize: q.pageSize, ...(q.status ? { status: q.status } : {}) },
      })
      .pipe(
        map((res): Result => ({ ok: true, res })),
        catchError((err: unknown) => of<Result>({ ok: false, message: backendMessage(err) })),
      );
  }

  protected canConfirm(item: NegotiationItem): boolean {
    return this.isSupplier() && item.status === 'QUOTED';
  }

  protected isConfirming(item: NegotiationItem): boolean {
    return this.confirmations.pending().has(item.id);
  }

  /** RF-F4: el boton queda deshabilitado mientras la solicitud esta en curso; al terminar se refresca la lista. */
  protected confirm(item: NegotiationItem): void {
    if (!this.canConfirm(item) || this.isConfirming(item)) return;
    this.notice.set(null);
    this.confirmations
      .confirm(item.id)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe((outcome) => {
        this.notice.set({
          ok: outcome.kind === 'ok',
          message: `Negociación #${item.id}: ${this.confirmations.message(outcome)}`,
        });
        this.refresh$.next();
      });
  }

  /** RF-09: solo un operador y solo en DISBURSEMENT_FAILED (RN-13); el backend vuelve a validar ambas cosas. */
  protected canRecover(item: NegotiationItem): boolean {
    return this.isOperator() && item.status === 'DISBURSEMENT_FAILED';
  }

  protected isRecovering(item: NegotiationItem): boolean {
    return this.recovery.pending().has(item.id);
  }

  protected runningAction(item: NegotiationItem): RecoveryAction | undefined {
    return this.running().get(item.id);
  }

  /**
   * RF-09: reintentar o cerrar. Cerrar libera el cupo y las facturas y no se puede deshacer: se pide confirmacion.
   * Los dos botones quedan deshabilitados mientras la solicitud esta en curso; al terminar se refresca la lista.
   */
  protected recover(action: RecoveryAction, item: NegotiationItem): void {
    if (!this.canRecover(item) || this.isRecovering(item)) return;
    if (
      action === 'close' &&
      !window.confirm(
        `¿Cerrar la negociación #${item.id}? Se liberarán el cupo y las facturas y no se podrá reintentar el desembolso.`,
      )
    )
      return;
    this.notice.set(null);
    this.setRunning(item.id, action);
    this.recovery
      .run(action, item.id)
      .pipe(
        finalize(() => this.setRunning(item.id, null)),
        takeUntilDestroyed(this.destroyRef),
      )
      .subscribe((outcome) => {
        this.notice.set({
          ok: outcome.kind === 'ok',
          message: `Negociación #${item.id}: ${this.recovery.message(action, outcome)}`,
        });
        this.refresh$.next();
      });
  }

  private setRunning(id: number, action: RecoveryAction | null): void {
    this.running.update((current) => {
      const next = new Map(current);
      if (action) next.set(id, action);
      else next.delete(id);
      return next;
    });
  }

  protected goTo(page: number): void {
    const total = this.response()?.totalPages ?? 1;
    if (page < 1 || page > Math.max(total, 1)) return;
    this.query.update((q) => ({ ...q, page }));
  }

  protected changePageSize(event: Event): void {
    const pageSize = Number((event.target as HTMLSelectElement).value);
    if (!PAGE_SIZES.includes(pageSize as (typeof PAGE_SIZES)[number])) return;
    this.query.update((q) => ({ ...q, page: 1, pageSize }));
  }

  /** RF-08: al cambiar el filtro se vuelve a la pagina 1. Solo el operador ve el selector. */
  protected changeStatus(event: Event): void {
    const value = (event.target as HTMLSelectElement).value;
    if (value !== '' && !isNegotiationStatus(value)) return;
    this.query.update((q) => ({ ...q, page: 1, status: value === '' ? null : value }));
  }

  protected statusName(status: NegotiationStatus): string {
    return statusLabel(status);
  }

  protected label(item: NegotiationItem): string {
    return statusLabel(item.status);
  }

  protected badgeClass(item: NegotiationItem): string {
    return statusBadgeClass(item.status);
  }

  protected dateTime(iso: string): string {
    return businessDateTime(iso);
  }
}
