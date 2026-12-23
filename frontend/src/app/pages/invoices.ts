import { DecimalPipe } from '@angular/common';
import { HttpClient } from '@angular/common/http';
import { Component, ElementRef, computed, inject, signal, viewChild } from '@angular/core';
import { InvoiceItem, InvoiceListResponse, backendMessage } from '../core/api';
import { QuoteDialog } from './quote-dialog';
import { ReasonsDialog } from './reasons-dialog';

/**
 * RF-F2: facturas del proveedor con seleccion de las elegibles (la elegibilidad la decide el backend).
 * RF-F3: las seleccionadas se cotizan desde el boton "Cotizar".
 * Las no elegibles tienen un boton que abre las razones que manda el backend.
 */
@Component({
  selector: 'app-invoices',
  imports: [DecimalPipe, QuoteDialog, ReasonsDialog],
  template: `
    <h1 #heading tabindex="-1">Facturas</h1>

    <div aria-live="polite" aria-atomic="true" class="visually-hidden">{{ status() }}</div>

    @if (error()) {
      <div class="banner banner--error" role="alert">
        <span>{{ error() }}</span>
        <button type="button" class="btn btn--secondary" (click)="load()">Reintentar</button>
      </div>
    } @else if (loading()) {
      <p class="muted" role="status">Cargando facturas…</p>
    } @else if (items().length === 0) {
      <p class="muted">No tiene facturas registradas.</p>
    } @else {
      <div class="table-toolbar">
        <p id="selection-summary" class="selection-summary">
          {{ selectedCount() }} de {{ eligibleCount() }} facturas elegibles seleccionadas
        </p>
        <button
          #quoteButton
          type="button"
          class="btn btn--primary table-toolbar__action"
          [disabled]="selectedCount() === 0"
          aria-describedby="selection-summary"
          (click)="openQuote()"
        >
          Cotizar
        </button>
      </div>

      <div class="table-wrap">
        <table class="table">
          <caption class="visually-hidden">
            Facturas del proveedor. Solo se pueden seleccionar las facturas elegibles.
          </caption>
          <thead>
            <tr>
              <th scope="col" class="col-check">
                <input
                  type="checkbox"
                  id="select-all"
                  [checked]="allSelected()"
                  [indeterminate]="someSelected()"
                  [disabled]="eligibleCount() === 0"
                  (change)="toggleAll()"
                  aria-label="Seleccionar todas las facturas elegibles"
                />
              </th>
              <th scope="col">Factura</th>
              <th scope="col" class="num">Valor (USD)</th>
              <th scope="col">Vencimiento</th>
              <th scope="col">Estado</th>
              <th scope="col" class="num">Plazo (días)</th>
              <th scope="col" class="col-actions"><span class="visually-hidden">Acciones</span></th>
            </tr>
          </thead>
          <tbody>
            @for (item of items(); track item.id) {
              <tr
                [class.row--selected]="selected().has(item.id)"
                [class.row--disabled]="!item.eligible"
              >
                <td class="col-check">
                  <input
                    type="checkbox"
                    [id]="'inv-' + item.id"
                    [checked]="selected().has(item.id)"
                    [disabled]="!item.eligible"
                    (change)="toggle(item)"
                    [attr.aria-label]="'Seleccionar factura ' + item.invoice"
                    [attr.aria-describedby]="item.eligible ? null : 'inv-reasons-' + item.id"
                  />
                  @if (!item.eligible) {
                    <span [id]="'inv-reasons-' + item.id" class="visually-hidden">
                      No elegible: {{ reasons(item) }}
                    </span>
                  }
                </td>
                <th scope="row" data-label="Factura">
                  <label [for]="'inv-' + item.id">{{ item.invoice }}</label>
                </th>
                <td class="num" data-label="Valor (USD)">{{ item.amount | number: '1.2-2' }}</td>
                <td data-label="Vencimiento">{{ item.dueDate }}</td>
                <td data-label="Estado">
                  <span class="badge">{{ item.status }}</span>
                </td>
                <td class="num" data-label="Plazo">{{ item.termDays }}</td>
                <td class="col-actions" [class.col-actions--empty]="item.eligible">
                  @if (!item.eligible) {
                    <span
                      class="tooltip-host"
                      [class.tooltip-host--dismissed]="dismissedTip() === item.id"
                      (mouseleave)="dismissedTip.set(null)"
                    >
                      <button
                        type="button"
                        class="btn btn--icon"
                        [attr.aria-label]="
                          'Ver razones de no elegibilidad de la factura ' + item.invoice
                        "
                        [attr.aria-describedby]="'inv-tip-' + item.id"
                        (click)="openReasons(item, $event)"
                        (keydown.escape)="dismissedTip.set(item.id)"
                        (blur)="dismissedTip.set(null)"
                      >
                        <svg
                          viewBox="0 0 24 24"
                          width="20"
                          height="20"
                          aria-hidden="true"
                          focusable="false"
                        >
                          <circle
                            cx="12"
                            cy="12"
                            r="10"
                            fill="none"
                            stroke="currentColor"
                            stroke-width="2"
                          />
                          <path
                            d="M12 11v6"
                            stroke="currentColor"
                            stroke-width="2"
                            stroke-linecap="round"
                          />
                          <circle cx="12" cy="7.5" r="1.25" fill="currentColor" />
                        </svg>
                      </button>
                      <span [id]="'inv-tip-' + item.id" role="tooltip" class="tooltip">
                        {{ reasonsHint(item) }}
                      </span>
                    </span>
                  }
                </td>
              </tr>
            }
          </tbody>
        </table>
      </div>
    }

    @if (quoteOpen()) {
      <app-quote-dialog [invoices]="quoteInvoices()" (quoted)="refresh()" (closed)="closeQuote()" />
    }

    @if (reasonsInvoice(); as invoice) {
      <app-reasons-dialog [invoice]="invoice" (closed)="closeReasons()" />
    }
  `,
})
export class Invoices {
  private readonly http = inject(HttpClient);

  protected readonly loading = signal(true);
  protected readonly error = signal<string | null>(null);
  protected readonly items = signal<InvoiceItem[]>([]);
  protected readonly selected = signal<ReadonlySet<number>>(new Set());
  protected readonly quoteOpen = signal(false);
  /** Facturas del modal, fijadas al abrirlo para que refrescar la tabla no cambie lo que se cotiza. */
  protected readonly quoteInvoices = signal<InvoiceItem[]>([]);
  /** Factura cuyas razones de no elegibilidad se muestran en el dialogo. */
  protected readonly reasonsInvoice = signal<InvoiceItem | null>(null);
  /** Tooltip ocultado con Esc (WCAG 1.4.13) hasta que el boton pierda el foco o el puntero salga. */
  protected readonly dismissedTip = signal<number | null>(null);
  private reasonsTrigger: HTMLElement | null = null;

  private readonly heading = viewChild.required<ElementRef<HTMLElement>>('heading');
  private readonly quoteButton = viewChild<ElementRef<HTMLButtonElement>>('quoteButton');

  private readonly eligibleIds = computed(() =>
    this.items()
      .filter((i) => i.eligible)
      .map((i) => i.id),
  );
  protected readonly eligibleCount = computed(() => this.eligibleIds().length);
  protected readonly selectedCount = computed(() => this.selected().size);
  protected readonly allSelected = computed(
    () => this.eligibleCount() > 0 && this.selectedCount() === this.eligibleCount(),
  );
  protected readonly someSelected = computed(
    () => this.selectedCount() > 0 && this.selectedCount() < this.eligibleCount(),
  );

  /** Texto anunciado por lectores de pantalla (aria-live). */
  protected readonly status = computed(() => {
    if (this.loading()) return 'Cargando facturas';
    if (this.error()) return '';
    const n = this.selectedCount();
    return `${this.items().length} facturas cargadas. ${n} ${n === 1 ? 'seleccionada' : 'seleccionadas'} de ${this.eligibleCount()} elegibles.`;
  });

  constructor() {
    this.load();
  }

  protected load(): void {
    this.loading.set(true);
    this.fetch();
  }

  /** Recarga la tabla sin ocultarla (despues de cotizar, para reflejar las facturas retenidas). */
  protected refresh(): void {
    this.fetch();
  }

  private fetch(): void {
    this.error.set(null);
    this.http.get<InvoiceListResponse>('/invoices').subscribe({
      next: (res) => {
        this.items.set(res.items);
        this.selected.set(new Set());
        this.loading.set(false);
      },
      error: (err: unknown) => {
        this.error.set(backendMessage(err));
        this.loading.set(false);
      },
    });
  }

  protected toggle(item: InvoiceItem): void {
    if (!item.eligible) return;
    const next = new Set(this.selected());
    if (next.has(item.id)) next.delete(item.id);
    else next.add(item.id);
    this.selected.set(next);
  }

  protected toggleAll(): void {
    this.selected.set(this.allSelected() ? new Set() : new Set(this.eligibleIds()));
  }

  protected openQuote(): void {
    const selected = this.selected();
    const invoices = this.items().filter((i) => i.eligible && selected.has(i.id));
    if (invoices.length === 0) return;
    this.quoteInvoices.set(invoices);
    this.quoteOpen.set(true);
  }

  protected closeQuote(): void {
    this.quoteOpen.set(false);
    // El dialogo devuelve el foco al boton, pero si la tabla se refresco la seleccion queda vacia
    // y el boton deshabilitado: en ese caso el foco va al titulo de la pagina.
    queueMicrotask(() => {
      const button = this.quoteButton()?.nativeElement;
      if (button && !button.disabled) button.focus();
      else this.heading().nativeElement.focus();
    });
  }

  protected openReasons(item: InvoiceItem, event: Event): void {
    this.reasonsTrigger = event.currentTarget as HTMLElement;
    this.reasonsInvoice.set(item);
  }

  protected closeReasons(): void {
    this.reasonsInvoice.set(null);
    // Si la tabla se refresco mientras estaba abierto, el boton ya no existe: el foco va al titulo.
    const trigger = this.reasonsTrigger;
    this.reasonsTrigger = null;
    queueMicrotask(() => {
      if (trigger?.isConnected) trigger.focus();
      else this.heading().nativeElement.focus();
    });
  }

  protected reasonsHint(item: InvoiceItem): string {
    const n = item.ineligibilityReasons.length;
    return n === 1
      ? 'Tiene 1 razón por la que no es elegible'
      : `Tiene ${n} razones por las que no es elegible`;
  }

  protected reasons(item: InvoiceItem): string {
    return item.ineligibilityReasons.map((r) => r.message).join(' ');
  }
}
