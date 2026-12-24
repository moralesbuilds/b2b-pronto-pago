import { CurrencyPipe, DecimalPipe, PercentPipe } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import {
  Component,
  DestroyRef,
  ElementRef,
  afterNextRender,
  computed,
  inject,
  input,
  output,
  signal,
  viewChild,
} from '@angular/core';
import { Router } from '@angular/router';
import { Subscription } from 'rxjs';
import { InvoiceItem, QuoteInvoicesResponse, QuotedInvoice, backendMessage } from '../core/api';
import { AuthService } from '../core/auth.service';
import { ConfirmService } from '../core/confirm.service';
import { QuoteService } from '../core/quote.service';
import { QuotaBar } from '../layout/quota-bar';

type View =
  | { kind: 'confirm' }
  | { kind: 'loading' }
  | { kind: 'ok'; res: QuoteInvoicesResponse; validityMs: number; receivedAt: number }
  | { kind: 'failed'; res: QuoteInvoicesResponse }
  | { kind: 'error'; message: string };

/**
 * RF-F3: confirma las facturas seleccionadas, las cotiza y muestra el desglose y la vigencia que entrega
 * el backend. No calcula dinero: solo da formato a lo que responde POST /quote_invoices.
 * RF-F4: con la cotizacion vigente, el proveedor la confirma desde aqui y pasa al detalle de la negociacion.
 */
@Component({
  selector: 'app-quote-dialog',
  imports: [CurrencyPipe, DecimalPipe, PercentPipe, QuotaBar],
  template: `
    <dialog
      #dialog
      class="dialog"
      aria-labelledby="quote-title"
      [attr.aria-busy]="view().kind === 'loading' || confirming()"
      (cancel)="onCancel($event)"
      (close)="closed.emit()"
    >
      <header class="dialog__header">
        <h2 id="quote-title" #title tabindex="-1">{{ heading() }}</h2>
      </header>
      <app-quota-bar />

      <div aria-live="polite" aria-atomic="true" class="visually-hidden">{{ announcement() }}</div>

      <div class="dialog__body">
        @switch (view().kind) {
          @case ('ok') {
            @if (okResponse(); as res) {
              @if (expired()) {
                <div class="banner banner--error" role="alert">
                  La cotización venció. Cierre esta ventana y vuelva a cotizar.
                </div>
              }
              @if (confirmError(); as message) {
                <div class="banner banner--error" role="alert">{{ message }}</div>
              }

              <dl class="quote-summary">
                <div>
                  <dt>Neto a recibir</dt>
                  <dd class="quote-summary__net">
                    {{ res.totals?.net | currency: 'USD' : 'symbol' : '1.2-2' }}
                  </dd>
                </div>
                <div>
                  <dt>Fecha valor</dt>
                  <dd>{{ res.valueDate }}</dd>
                </div>
                <div>
                  <dt>Vigencia restante</dt>
                  <dd>
                    <span role="timer" [class.quote-summary__expired]="expired()">
                      {{ expired() ? 'Vencida' : remainingText() }}
                    </span>
                    <span class="muted quote-summary__hint"
                      >(vence a las {{ expiresAtTime() }})</span
                    >
                  </dd>
                </div>
                <div>
                  <dt>Negociación</dt>
                  <dd>#{{ res.negotiationId }}</dd>
                </div>
              </dl>

              <p class="muted quote-note">
                Cotizar no reserva las facturas ni el cupo. La cotización vence a los 15 minutos o
                al cambiar el día hábil.
              </p>

              <div class="table-wrap">
                <table class="table quote-table">
                  <caption class="visually-hidden">
                    Desglose de la cotización por factura, en USD
                  </caption>
                  <thead>
                    <tr>
                      <th scope="col">Factura</th>
                      <th scope="col" class="num">Valor</th>
                      <th scope="col" class="num">Plazo (días)</th>
                      <th scope="col" class="num">Tasa anual</th>
                      <th scope="col" class="num">Descuento</th>
                      <th scope="col" class="num">Comisión</th>
                      <th scope="col" class="num">Neto</th>
                    </tr>
                  </thead>
                  <tbody>
                    @for (line of res.invoices; track line.invoice) {
                      <tr>
                        <th scope="row" data-label="Factura">{{ line.invoice }}</th>
                        <td class="num" data-label="Valor">
                          {{ line.amount | currency: 'USD' : 'symbol' : '1.2-2' }}
                        </td>
                        <td class="num" data-label="Plazo">{{ line.termDays }} días</td>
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
                  @if (res.totals; as totals) {
                    <tfoot>
                      <tr>
                        <th scope="row" data-label="Totales">Totales</th>
                        <td class="num" data-label="Valor">
                          {{ totals.amount | currency: 'USD' : 'symbol' : '1.2-2' }}
                        </td>
                        <td class="num quote-table__empty" aria-hidden="true"></td>
                        <td class="num quote-table__empty" aria-hidden="true"></td>
                        <td class="num" data-label="Descuento">
                          {{ totals.discount | currency: 'USD' : 'symbol' : '1.2-2' }}
                        </td>
                        <td class="num" data-label="Comisión">
                          {{ totals.commission | currency: 'USD' : 'symbol' : '1.2-2' }}
                        </td>
                        <td class="num" data-label="Neto">
                          {{ totals.net | currency: 'USD' : 'symbol' : '1.2-2' }}
                        </td>
                      </tr>
                    </tfoot>
                  }
                </table>
              </div>
            }
          }

          @case ('failed') {
            <div class="banner banner--error" role="alert">
              No se cotizó ninguna factura: {{ rejectedCount() }} de {{ failedInvoices().length }}
              {{ failedInvoices().length === 1 ? 'tiene' : 'tienen' }} problemas. Quite o corrija
              las facturas rechazadas y vuelva a cotizar.
            </div>
            <ul class="quote-results">
              @for (line of failedInvoices(); track line.invoice) {
                <li class="quote-result" [class.quote-result--error]="hasErrors(line)">
                  <div class="quote-result__head">
                    <strong>{{ line.invoice }}</strong>
                    @if (hasErrors(line)) {
                      <span class="badge badge--error">Rechazada</span>
                    } @else {
                      <span class="badge">Válida</span>
                    }
                  </div>
                  @if (hasErrors(line)) {
                    <ul class="quote-result__errors">
                      @for (err of line.errors; track err.code) {
                        <li>{{ err.message }}</li>
                      }
                    </ul>
                  } @else {
                    <p class="muted quote-result__detail">
                      Neto {{ line.net | currency: 'USD' : 'symbol' : '1.2-2' }}
                    </p>
                  }
                </li>
              }
            </ul>
          }

          @default {
            @if (errorMessage(); as message) {
              <div class="banner banner--error" role="alert">{{ message }}</div>
            }
            <p>
              Se
              {{
                invoices().length === 1
                  ? 'cotizará 1 factura'
                  : 'cotizarán ' + invoices().length + ' facturas'
              }}. Cotizar no reserva las facturas ni el cupo.
            </p>
            <div class="table-wrap">
              <table class="table quote-table">
                <caption class="visually-hidden">
                  Facturas seleccionadas para cotizar
                </caption>
                <thead>
                  <tr>
                    <th scope="col">Factura</th>
                    <th scope="col" class="num">Valor (USD)</th>
                    <th scope="col">Vencimiento</th>
                  </tr>
                </thead>
                <tbody>
                  @for (item of invoices(); track item.id) {
                    <tr>
                      <th scope="row" data-label="Factura">{{ item.invoice }}</th>
                      <td class="num" data-label="Valor (USD)">
                        {{ item.amount | number: '1.2-2' }}
                      </td>
                      <td data-label="Vencimiento">{{ item.dueDate }}</td>
                    </tr>
                  }
                </tbody>
              </table>
            </div>
          }
        }
      </div>

      <footer class="dialog__footer">
        @switch (view().kind) {
          @case ('ok') {
            @if (isSupplier()) {
              <button
                type="button"
                class="btn btn--secondary"
                [disabled]="confirming()"
                (click)="close()"
              >
                Cerrar
              </button>
              <button
                type="button"
                class="btn btn--primary"
                [disabled]="confirming() || expired()"
                (click)="confirm()"
              >
                {{ confirming() ? 'Confirmando…' : 'Confirmar' }}
              </button>
            } @else {
              <button type="button" class="btn btn--primary" (click)="close()">Cerrar</button>
            }
          }
          @case ('failed') {
            <button type="button" class="btn btn--primary" (click)="close()">Cerrar</button>
          }
          @default {
            <button
              type="button"
              class="btn btn--secondary"
              [disabled]="view().kind === 'loading'"
              (click)="close()"
            >
              Cancelar
            </button>
            <button
              type="button"
              class="btn btn--primary"
              [disabled]="view().kind === 'loading'"
              (click)="submit()"
            >
              @if (view().kind === 'loading') {
                Cotizando…
              } @else if (view().kind === 'error') {
                Reintentar
              } @else {
                Cotizar
              }
            </button>
          }
        }
      </footer>
    </dialog>
  `,
})
export class QuoteDialog {
  private readonly quotes = inject(QuoteService);
  private readonly confirmations = inject(ConfirmService);
  private readonly router = inject(Router);
  private readonly auth = inject(AuthService);

  /** Facturas seleccionadas (todas elegibles segun GET /invoices). */
  readonly invoices = input.required<InvoiceItem[]>();
  /** Se emite cuando el backend guarda la cotizacion (201). */
  readonly quoted = output<QuoteInvoicesResponse>();
  /** Se emite cuando la cotizacion queda confirmada (202), justo antes de ir al detalle. */
  readonly confirmed = output<number>();
  readonly closed = output<void>();

  private readonly dialog = viewChild.required<ElementRef<HTMLDialogElement>>('dialog');
  private readonly title = viewChild.required<ElementRef<HTMLElement>>('title');

  protected readonly view = signal<View>({ kind: 'confirm' });
  private readonly now = signal(performance.now());
  /** Motivo por el que no se confirmo (rechazo de negocio o falla para reintentar). */
  protected readonly confirmError = signal<string | null>(null);
  private confirmRequest?: Subscription;

  /**
   * RN-18: una clave por intento. Solo se reusa si el intento anterior no obtuvo respuesta (error de red),
   * porque no se sabe si el backend lo proceso; repetirla devuelve la respuesta guardada sin efectos nuevos.
   */
  private idempotencyKey = this.quotes.newIdempotencyKey();
  private request?: Subscription;
  private timer?: ReturnType<typeof setInterval>;

  protected readonly heading = computed(() => {
    switch (this.view().kind) {
      case 'ok':
        return 'Cotización';
      case 'failed':
        return 'No fue posible cotizar';
      default:
        return 'Cotizar facturas';
    }
  });

  protected readonly okResponse = computed(() => {
    const view = this.view();
    return view.kind === 'ok' ? view.res : null;
  });

  protected readonly failedInvoices = computed(() => {
    const view = this.view();
    return view.kind === 'failed' ? view.res.invoices : [];
  });

  protected readonly rejectedCount = computed(
    () => this.failedInvoices().filter((line) => this.hasErrors(line)).length,
  );

  /** RF-F4: solo un proveedor confirma (RN-13). */
  protected readonly isSupplier = computed(() => this.auth.user()?.role === 'SUPPLIER');

  /** true mientras hay una confirmacion en curso para esta cotizacion. */
  protected readonly confirming = computed(() => {
    const id = this.okResponse()?.negotiationId;
    return id !== undefined && this.confirmations.pending().has(id);
  });

  protected readonly errorMessage = computed(() => {
    const view = this.view();
    return view.kind === 'error' ? view.message : null;
  });

  /** Milisegundos de vigencia que quedan: la del backend menos lo que paso desde que llego la respuesta. */
  private readonly remainingMs = computed(() => {
    const view = this.view();
    if (view.kind !== 'ok') return 0;
    return Math.max(0, view.validityMs - (this.now() - view.receivedAt));
  });

  protected readonly expired = computed(
    () => this.view().kind === 'ok' && this.remainingMs() === 0,
  );

  protected readonly remainingText = computed(() => {
    const totalSeconds = Math.ceil(this.remainingMs() / 1000);
    const minutes = Math.floor(totalSeconds / 60);
    const seconds = totalSeconds % 60;
    return `${minutes}:${seconds.toString().padStart(2, '0')}`;
  });

  /** Hora de vencimiento tal como la entrega el backend (hora del negocio). */
  protected readonly expiresAtTime = computed(
    () => this.okResponse()?.expiresAt?.substring(11, 16) ?? '',
  );

  /** Texto para lectores de pantalla (aria-live). El contador visible no se anuncia cada segundo. */
  protected readonly announcement = computed(() => {
    const view = this.view();
    switch (view.kind) {
      case 'loading':
        return 'Cotizando facturas';
      case 'ok': {
        if (this.confirming()) return 'Confirmando la cotización';
        const confirmError = this.confirmError();
        if (confirmError) return confirmError;
        if (this.expired()) return 'La cotización venció.';
        const minutes = Math.round(view.validityMs / 60000);
        return `Cotización lista. Vigente por ${minutes} ${minutes === 1 ? 'minuto' : 'minutos'}.`;
      }
      case 'failed':
        return `No se cotizó ninguna factura. ${this.rejectedCount()} rechazadas.`;
      case 'error':
        return view.message;
      default:
        return '';
    }
  });

  constructor() {
    afterNextRender(() => {
      const dialog = this.dialog().nativeElement;
      if (!dialog.open) dialog.showModal();
    });
    inject(DestroyRef).onDestroy(() => {
      this.request?.unsubscribe();
      this.confirmRequest?.unsubscribe();
      this.stopTimer();
    });
  }

  protected submit(): void {
    if (this.view().kind === 'loading') return;
    const codes = this.invoices().map((item) => item.invoice);

    this.view.set({ kind: 'loading' });
    this.request = this.quotes.quote(codes, this.idempotencyKey).subscribe({
      next: (res) => {
        if (res.result === 'ok') {
          const validityMs = Date.parse(res.expiresAt ?? '') - Date.parse(res.quotedAt ?? '');
          this.view.set({
            kind: 'ok',
            res,
            validityMs: Number.isFinite(validityMs) ? Math.max(0, validityMs) : 0,
            receivedAt: performance.now(),
          });
          this.startTimer();
          this.quoted.emit(res);
        } else {
          this.view.set({ kind: 'failed', res });
        }
        this.focusTitle();
      },
      error: (err: unknown) => {
        const noResponse = err instanceof HttpErrorResponse && err.status === 0;
        if (!noResponse) this.idempotencyKey = this.quotes.newIdempotencyKey();
        this.view.set({ kind: 'error', message: backendMessage(err) });
        this.focusTitle();
      },
    });
  }

  /** RF-F4: confirma la cotizacion mostrada. Mientras hay una solicitud en curso el boton esta deshabilitado. */
  protected confirm(): void {
    const negotiationId = this.okResponse()?.negotiationId;
    if (negotiationId === undefined || this.confirming() || this.expired()) return;

    this.confirmError.set(null);
    this.confirmRequest = this.confirmations.confirm(negotiationId).subscribe((outcome) => {
      if (outcome.kind === 'ok') {
        this.stopTimer();
        this.confirmed.emit(negotiationId);
        void this.router.navigate(['/negociaciones', negotiationId]);
        return;
      }
      this.confirmError.set(this.confirmations.message(outcome));
      this.focusTitle();
    });
  }

  protected close(): void {
    const dialog = this.dialog().nativeElement;
    if (dialog.open) dialog.close();
    else this.closed.emit();
  }

  /** Esc no cierra mientras se espera la respuesta, para no perder el resultado. */
  protected onCancel(event: Event): void {
    if (this.view().kind === 'loading' || this.confirming()) event.preventDefault();
  }

  protected hasErrors(line: QuotedInvoice): boolean {
    return (line.errors?.length ?? 0) > 0;
  }

  private focusTitle(): void {
    // Tras cambiar de vista, el foco va al titulo para que el lector de pantalla lea el resultado desde arriba.
    queueMicrotask(() => this.title().nativeElement.focus());
  }

  private startTimer(): void {
    this.stopTimer();
    this.now.set(performance.now());
    this.timer = setInterval(() => {
      this.now.set(performance.now());
      if (this.remainingMs() === 0) this.stopTimer();
    }, 1000);
  }

  private stopTimer(): void {
    if (this.timer !== undefined) clearInterval(this.timer);
    this.timer = undefined;
  }
}
