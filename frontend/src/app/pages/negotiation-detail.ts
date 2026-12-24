import { CurrencyPipe, PercentPipe } from '@angular/common';
import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { Component, DestroyRef, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Subject, catchError, exhaustMap, map, merge, of, switchMap, takeWhile, timer } from 'rxjs';
import { NegotiationDetail as Detail, NegotiationEventDetail, backendMessage } from '../core/api';
import { AuthService } from '../core/auth.service';
import { CancelOutcome, CancelService } from '../core/cancel.service';
import { ConfirmService } from '../core/confirm.service';
import {
  POLL_INTERVAL_MS,
  actorLabel,
  businessDateTime,
  eventDescription,
  eventTitle,
  isFinalStatus,
  statusBadgeClass,
  statusLabel,
} from '../core/negotiations';
import { CancelDialog } from './cancel-dialog';

type Result =
  | { kind: 'ok'; res: Detail }
  | { kind: 'notFound'; message: string }
  | { kind: 'error'; message: string };

/**
 * RF-F5: detalle de una negociacion con sus facturas y su linea de tiempo (RN-20). Se consulta cada
 * {@link POLL_INTERVAL_MS} ms hasta que llega a un estado final; un 404 (no existe o es ajena, RN-19) detiene
 * la consulta. RF-F4: un proveedor confirma desde el resumen una negociacion en QUOTED. RF-06: un proveedor cancela
 * una negociacion CONFIRMED si el backend incluye CANCEL en allowedActions.
 */
@Component({
  selector: 'app-negotiation-detail',
  imports: [CurrencyPipe, PercentPipe, RouterLink, CancelDialog],
  template: `
    <a routerLink="/negociaciones" class="btn btn--ghost back-link">
      <span aria-hidden="true">←</span> Volver a negociaciones
    </a>

    <div aria-live="polite" aria-atomic="true" class="visually-hidden">{{ announcement() }}</div>

    @if (notFound(); as message) {
      <h1>Negociación</h1>
      <div class="banner banner--error" role="alert">{{ message }}</div>
    } @else if (detail(); as d) {
      <div class="detail-header">
        <h1>Negociación #{{ d.id }}</h1>
        <span [class]="badgeClass()">{{ label() }}</span>
      </div>

      @if (error()) {
        <div class="banner banner--error" role="alert">
          <span>{{ error() }}</span>
          <span>Se reintentará automáticamente.</span>
        </div>
      }

      @if (notice(); as n) {
        @if (n.ok) {
          <div class="banner banner--success">{{ n.message }}</div>
        } @else {
          <div class="banner banner--error" role="alert">{{ n.message }}</div>
        }
      }

      <p class="muted refresh-hint">
        @if (polling()) {
          El estado se actualiza automáticamente.
        } @else {
          La negociación está en un estado final; ya no cambia.
        }
      </p>

      <div class="detail-summary card">
        <dl class="quote-summary">
          <div>
            <dt>Neto a recibir</dt>
            <dd class="quote-summary__net">
              {{ d.totalNet | currency: 'USD' : 'symbol' : '1.2-2' }}
            </dd>
          </div>
          <div>
            <dt>Valor total</dt>
            <dd>{{ d.totalAmount | currency: 'USD' : 'symbol' : '1.2-2' }}</dd>
          </div>
          <div>
            <dt>Descuento total</dt>
            <dd>{{ d.totalDiscount | currency: 'USD' : 'symbol' : '1.2-2' }}</dd>
          </div>
          <div>
            <dt>Comisión total</dt>
            <dd>{{ d.totalCommission | currency: 'USD' : 'symbol' : '1.2-2' }}</dd>
          </div>
          <div>
            <dt>Fecha valor</dt>
            <dd>{{ d.valueDate }}</dd>
          </div>
          <div>
            <dt>Fecha cotización</dt>
            <dd>{{ dateTime(d.quotedAt) }}</dd>
          </div>
          <div>
            <dt>Fecha expiración</dt>
            <dd>{{ dateTime(d.expiresAt) }}</dd>
          </div>
          <div>
            <dt>Pagador</dt>
            <dd>{{ d.payer }}</dd>
          </div>
        </dl>
        @if (canConfirm()) {
          <div class="detail-summary__actions">
            <button
              type="button"
              class="btn btn--primary"
              [disabled]="confirming()"
              (click)="confirm()"
            >
              {{ confirming() ? 'Confirmando…' : 'Confirmar cotización' }}
            </button>
            <p class="muted detail-summary__hint">Reserva el cupo y las facturas.</p>
          </div>
        }
        @if (canCancel()) {
          <div class="detail-summary__actions">
            <button
              type="button"
              class="btn btn--danger"
              [disabled]="cancelOpen()"
              (click)="cancelOpen.set(true)"
            >
              Cancelar negociación
            </button>
            <p class="muted detail-summary__hint">Solo mientras el desembolso no haya comenzado.</p>
          </div>
        }
      </div>

      <!-- Fuera del @if de canCancel: si el desembolso empieza con el dialogo abierto, sigue abierto y el backend
           responde InvalidTransition. -->
      @if (cancelOpen()) {
        <app-cancel-dialog
          [negotiationId]="d.id"
          [totalNet]="d.totalNet"
          (finished)="onCancelled($event)"
          (closed)="cancelOpen.set(false)"
        />
      }

      @if (d.status === 'QUOTED') {
        <p class="muted quote-note">
          La cotización vence a los 15 minutos o al cambiar el día hábil.
        </p>
      }

      <div class="detail-columns">
        <section aria-labelledby="invoices-title">
          <h2 id="invoices-title" class="section-title">Facturas</h2>
          <div class="table-wrap">
            <table class="table table--stacked">
              <caption class="visually-hidden">
                Facturas de la negociación con el cálculo guardado al cotizar, en USD
              </caption>
              <thead>
                <tr>
                  <th scope="col">Factura</th>
                  <th scope="col" class="num">Valor</th>
                  <th scope="col">Vencimiento</th>
                  <th scope="col" class="num">Plazo (días)</th>
                  <th scope="col" class="num">Tasa anual</th>
                  <th scope="col" class="num">Descuento</th>
                  <th scope="col" class="num">Comisión</th>
                  <th scope="col" class="num">Neto</th>
                </tr>
              </thead>
              <tbody>
                @for (line of d.invoices; track line.invoice) {
                  <tr>
                    <th scope="row" data-label="Factura">{{ line.invoice }}</th>
                    <td class="num" data-label="Valor">
                      {{ line.amount | currency: 'USD' : 'symbol' : '1.2-2' }}
                    </td>
                    <td data-label="Vencimiento">{{ line.dueDate }}</td>
                    <td class="num" data-label="Plazo">{{ line.termDays }}</td>
                    <td class="num" data-label="Tasa anual">
                      {{ line.annualRate | percent: '1.2-2' }}
                    </td>
                    <td class="num" data-label="Descuento">
                      {{ line.discount | currency: 'USD' : 'symbol' : '1.2-2' }}
                    </td>
                    <td class="num" data-label="Comisión">
                      {{ line.commission | currency: 'USD' : 'symbol' : '1.2-2' }}
                    </td>
                    <td class="num" data-label="Neto">
                      {{ line.net | currency: 'USD' : 'symbol' : '1.2-2' }}
                    </td>
                  </tr>
                }
              </tbody>
            </table>
          </div>
        </section>

        <section aria-labelledby="timeline-title">
          <h2 id="timeline-title" class="section-title">Línea de tiempo</h2>
          @if (d.events.length === 0) {
            <p class="muted">Sin eventos registrados.</p>
          } @else {
            <ol class="timeline card" aria-label="Eventos, del más reciente al más antiguo">
              @for (event of d.events; track event.id) {
                <li class="timeline__item">
                  <h3 class="timeline__title">{{ title(event) }}</h3>
                  <p class="timeline__description">{{ description(event) }}</p>
                  <p class="timeline__meta muted">
                    <span>{{ actor(event) }}</span>
                    <span aria-hidden="true"> · </span>
                    <time [attr.datetime]="event.occurredAt">{{ dateTime(event.occurredAt) }}</time>
                  </p>
                </li>
              }
            </ol>
          }
        </section>
      </div>
    } @else if (error()) {
      <h1>Negociación</h1>
      <div class="banner banner--error" role="alert">
        <span>{{ error() }}</span>
        <span>Se reintentará automáticamente.</span>
      </div>
    } @else {
      <h1>Negociación</h1>
      <p class="muted" role="status">Cargando negociación…</p>
    }
  `,
})
export class NegotiationDetail {
  private readonly http = inject(HttpClient);
  private readonly auth = inject(AuthService);
  private readonly confirmations = inject(ConfirmService);
  private readonly cancellations = inject(CancelService);
  private readonly destroyRef = inject(DestroyRef);
  /** Pide una consulta inmediata (tras confirmar) sin esperar el siguiente intervalo. */
  private readonly refresh$ = new Subject<void>();

  protected readonly detail = signal<Detail | null>(null);
  protected readonly error = signal<string | null>(null);
  protected readonly notFound = signal<string | null>(null);
  protected readonly polling = signal(true);
  /** Resultado de la ultima confirmacion hecha desde esta pagina. */
  protected readonly notice = signal<{ ok: boolean; message: string } | null>(null);

  /** RF-F4: solo un proveedor confirma (RN-13), y solo una negociacion en QUOTED. */
  protected readonly canConfirm = computed(
    () => this.auth.user()?.role === 'SUPPLIER' && this.detail()?.status === 'QUOTED',
  );
  /** RF-06: el backend decide si se puede cancelar (RN-19); el frontend solo muestra el boton. */
  protected readonly canCancel = computed(
    () => this.detail()?.allowedActions?.includes('CANCEL') ?? false,
  );
  protected readonly cancelOpen = signal(false);
  protected readonly confirming = computed(() => {
    const id = this.detail()?.id;
    return id !== undefined && this.confirmations.pending().has(id);
  });

  protected readonly label = computed(() => {
    const d = this.detail();
    return d ? statusLabel(d.status) : '';
  });
  protected readonly badgeClass = computed(() => {
    const d = this.detail();
    return d ? statusBadgeClass(d.status) : 'badge';
  });

  /** Solo se anuncia el estado cuando cambia, no en cada consulta. */
  protected readonly announcement = computed(() => {
    if (this.notFound()) return '';
    if (this.confirming()) return 'Confirmando la cotización';
    const label = this.label();
    const state = label ? `Estado de la negociación: ${label}` : 'Cargando negociación';
    const notice = this.notice();
    // Un error ya lo anuncia su banner (role="alert").
    return notice?.ok ? `${notice.message} ${state}` : state;
  });

  constructor() {
    inject(ActivatedRoute)
      .paramMap.pipe(
        map((params) => Number(params.get('negotiationId'))),
        switchMap((id) => {
          this.detail.set(null);
          this.error.set(null);
          this.notFound.set(null);
          this.polling.set(true);
          this.notice.set(null);
          this.cancelOpen.set(false);
          if (!Number.isSafeInteger(id) || id <= 0) {
            return of<Result>({ kind: 'notFound', message: 'La negociación no existe.' });
          }
          return merge(timer(0, POLL_INTERVAL_MS), this.refresh$).pipe(
            exhaustMap(() => this.fetch(id)),
            // Se deja de consultar en un estado final o si la negociacion no existe (se entrega ese ultimo resultado).
            takeWhile(
              (r) => r.kind === 'error' || (r.kind === 'ok' && !isFinalStatus(r.res.status)),
              true,
            ),
          );
        }),
        takeUntilDestroyed(),
      )
      .subscribe((result) => {
        switch (result.kind) {
          case 'ok':
            this.detail.set(result.res);
            this.error.set(null);
            if (isFinalStatus(result.res.status)) this.polling.set(false);
            break;
          case 'notFound':
            this.notFound.set(result.message);
            this.polling.set(false);
            break;
          case 'error':
            this.error.set(result.message);
            break;
        }
      });
  }

  /** RF-F4: el boton queda deshabilitado mientras la solicitud esta en curso; al terminar se consulta de nuevo. */
  protected confirm(): void {
    const id = this.detail()?.id;
    if (id === undefined || !this.canConfirm() || this.confirming()) return;
    this.notice.set(null);
    this.confirmations
      .confirm(id)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe((outcome) => {
        this.notice.set({
          ok: outcome.kind === 'ok',
          message: this.confirmations.message(outcome),
        });
        this.refresh$.next();
      });
  }

  /**
   * RF-06: resultado de la cancelacion (exito o rechazo de negocio). En ambos casos se consulta de inmediato: tras
   * el exito para mostrar CANCELLED; ante InvalidTransition porque el desembolso ya comenzo y el estado cambio. El
   * cupo lo refresca CancelService; la lista se vuelve a consultar al regresar a ella.
   */
  protected onCancelled(outcome: CancelOutcome): void {
    this.notice.set({ ok: outcome.kind === 'ok', message: this.cancellations.message(outcome) });
    this.refresh$.next();
  }

  private fetch(id: number) {
    return this.http.get<Detail>(`/negotiations/${id}`).pipe(
      map((res): Result => ({ kind: 'ok', res })),
      catchError((err: unknown) =>
        of<Result>(
          err instanceof HttpErrorResponse && err.status === 404
            ? { kind: 'notFound', message: backendMessage(err) }
            : { kind: 'error', message: backendMessage(err) },
        ),
      ),
    );
  }

  protected title(event: NegotiationEventDetail): string {
    return eventTitle(event);
  }

  protected description(event: NegotiationEventDetail): string {
    return eventDescription(event);
  }

  protected actor(event: NegotiationEventDetail): string {
    return actorLabel(event.actor);
  }

  protected dateTime(iso: string): string {
    return businessDateTime(iso);
  }
}
