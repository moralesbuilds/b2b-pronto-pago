import { CurrencyPipe } from '@angular/common';
import { Component, inject, signal } from '@angular/core';
import { QuotaService } from '../core/quota.service';

interface QuotaField {
  key: 'available' | 'limit' | 'reserved' | 'used';
  label: string;
  /** 1 = siempre visible; el resto se muestra segun el ancho disponible (ver .quota-bar en styles.css). */
  priority: 1 | 2 | 3 | 4;
}

/** Orden de prioridad: el cupo disponible primero y siempre visible. */
const FIELDS: readonly QuotaField[] = [
  { key: 'available', label: 'Cupo disponible', priority: 1 },
  { key: 'limit', label: 'Límite', priority: 2 },
  { key: 'reserved', label: 'Reservado', priority: 3 },
  { key: 'used', label: 'Utilizado', priority: 4 },
];

/**
 * RF-F6: barra con el cupo del pagador, debajo de la barra de titulo del layout y de los modales (igual en ambos).
 * Muestra los campos que caben en su ancho (container queries); los demas pasan a una seccion plegable.
 * Solo da formato a los montos que entrega el backend: no recalcula dinero.
 */
@Component({
  selector: 'app-quota-bar',
  imports: [CurrencyPipe],
  host: { class: 'quota-bar' },
  template: `
    <section
      class="quota-bar__inner"
      aria-label="Cupo del pagador"
      [attr.aria-busy]="quota.loading()"
    >
      @if (quota.quota(); as q) {
        <dl class="quota-bar__fields">
          @for (field of fields; track field.key) {
            <div class="quota-bar__field" [attr.data-priority]="field.priority">
              <dt>{{ field.label }}</dt>
              <dd>{{ q[field.key] | currency: 'USD' : 'symbol' : '1.2-2' }}</dd>
            </div>
          }
        </dl>

        <button
          type="button"
          class="btn btn--ghost quota-bar__toggle"
          [attr.aria-controls]="panelId"
          [attr.aria-expanded]="expanded()"
          (click)="expanded.set(!expanded())"
        >
          {{ expanded() ? 'Menos' : 'Más' }}
          <span class="visually-hidden">detalle del cupo</span>
        </button>

        <dl [id]="panelId" class="quota-bar__panel" [hidden]="!expanded()">
          @for (field of collapsible; track field.key) {
            <div class="quota-bar__field" [attr.data-priority]="field.priority">
              <dt>{{ field.label }}</dt>
              <dd>{{ q[field.key] | currency: 'USD' : 'symbol' : '1.2-2' }}</dd>
            </div>
          }
        </dl>
      } @else if (quota.error(); as message) {
        <p class="quota-bar__message">Cupo no disponible: {{ message }}</p>
        <button type="button" class="btn btn--ghost quota-bar__retry" (click)="quota.refresh()">
          Reintentar
        </button>
      } @else {
        <p class="quota-bar__message muted">Consultando cupo…</p>
      }
    </section>
  `,
})
export class QuotaBar {
  private static nextId = 0;

  protected readonly quota = inject(QuotaService);

  protected readonly fields = FIELDS;
  protected readonly collapsible = FIELDS.filter((field) => field.priority > 1);
  protected readonly expanded = signal(false);
  protected readonly panelId = `quota-bar-panel-${QuotaBar.nextId++}`;
}
