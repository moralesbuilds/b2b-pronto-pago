import { DecimalPipe } from '@angular/common';
import { HttpClient } from '@angular/common/http';
import { Component, computed, inject, signal } from '@angular/core';
import { InvoiceItem, InvoiceListResponse, backendMessage } from '../core/api';

/** RF-F2: facturas del proveedor con seleccion de las elegibles (la elegibilidad la decide el backend). */
@Component({
  selector: 'app-invoices',
  imports: [DecimalPipe],
  template: `
    <h1>Facturas</h1>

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
      <p class="selection-summary" aria-hidden="true">
        {{ selectedCount() }} de {{ eligibleCount() }} facturas elegibles seleccionadas
      </p>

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
              <th scope="col" class="num">Plazo</th>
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
                  <span class="badge" [title]="reasons(item)">{{ item.status }}</span>
                </td>
                <td class="num" data-label="Plazo">{{ item.termDays }}</td>
              </tr>
            }
          </tbody>
        </table>
      </div>
    }
  `,
})
export class Invoices {
  private readonly http = inject(HttpClient);

  protected readonly loading = signal(true);
  protected readonly error = signal<string | null>(null);
  protected readonly items = signal<InvoiceItem[]>([]);
  protected readonly selected = signal<ReadonlySet<number>>(new Set());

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

  protected reasons(item: InvoiceItem): string {
    return item.ineligibilityReasons.map((r) => r.message).join(' ');
  }
}
