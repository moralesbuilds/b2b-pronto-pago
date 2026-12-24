import { Component, ElementRef, afterNextRender, input, output, viewChild } from '@angular/core';
import { InvoiceItem } from '../core/api';
import { QuotaBar } from '../layout/quota-bar';

/**
 * Muestra las razones por las que una factura no es elegible, tal como las manda el backend
 * en `ineligibilityReasons`. Solo lectura: no decide la elegibilidad.
 */
@Component({
  selector: 'app-reasons-dialog',
  imports: [QuotaBar],
  template: `
    <dialog
      #dialog
      class="dialog dialog--narrow"
      aria-labelledby="reasons-title"
      aria-describedby="reasons-intro"
      (close)="closed.emit()"
    >
      <header class="dialog__header">
        <h2 id="reasons-title" tabindex="-1">Factura {{ invoice().invoice }} no elegible</h2>
      </header>
      <app-quota-bar />

      <div class="dialog__body">
        <p id="reasons-intro">
          {{ invoice().ineligibilityReasons.length === 1 ? 'Razón' : 'Razones' }} por las que no se
          puede cotizar:
        </p>
        <ul class="reasons-list">
          @for (reason of invoice().ineligibilityReasons; track reason.code) {
            <li>{{ reason.message }}</li>
          }
        </ul>
      </div>

      <footer class="dialog__footer">
        <button type="button" class="btn btn--primary" (click)="close()">Cerrar</button>
      </footer>
    </dialog>
  `,
})
export class ReasonsDialog {
  readonly invoice = input.required<InvoiceItem>();
  readonly closed = output<void>();

  private readonly dialog = viewChild.required<ElementRef<HTMLDialogElement>>('dialog');

  constructor() {
    afterNextRender(() => {
      const dialog = this.dialog().nativeElement;
      if (!dialog.open) dialog.showModal();
    });
  }

  protected close(): void {
    const dialog = this.dialog().nativeElement;
    if (dialog.open) dialog.close();
    else this.closed.emit();
  }
}
