import { CurrencyPipe } from '@angular/common';
import {
  Component,
  DestroyRef,
  ElementRef,
  afterNextRender,
  inject,
  input,
  output,
  signal,
  viewChild,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { finalize } from 'rxjs';
import { CancelOutcome, CancelService } from '../core/cancel.service';

/**
 * RF-06: pide confirmacion antes de cancelar una negociacion CONFIRMED.
 * <p>
 * RN-18: la Idempotency-Key se crea al abrir el dialogo y se reutiliza en cada reintento mientras siga abierto. Si
 * no se sabe si la cancelacion se proceso (red, 5xx) el dialogo queda abierto con el error y "Cancelar negociación"
 * repite con la misma clave. Ante el exito o un rechazo de negocio emite `finished` y se cierra.
 * </p>
 * Mientras la solicitud esta en curso los botones quedan deshabilitados y Escape no cierra el dialogo.
 */
@Component({
  selector: 'app-cancel-dialog',
  imports: [CurrencyPipe],
  template: `
    <dialog
      #dialog
      class="dialog dialog--narrow"
      aria-labelledby="cancel-title"
      aria-describedby="cancel-intro"
      (cancel)="onEscape($event)"
      (close)="closed.emit()"
    >
      <header class="dialog__header">
        <h2 id="cancel-title" tabindex="-1">¿Cancelar la negociación #{{ negotiationId() }}?</h2>
      </header>

      <div class="dialog__body">
        @if (error(); as message) {
          <div class="banner banner--error" role="alert">{{ message }}</div>
        }
        <p id="cancel-intro">
          No se desembolsarán
          {{ totalNet() | currency: 'USD' : 'symbol' : '1.2-2' }}. Se liberarán el cupo reservado y
          las facturas, que podrá volver a cotizar. Esta acción no se puede deshacer.
        </p>
      </div>

      <footer class="dialog__footer">
        <button type="button" class="btn btn--secondary" [disabled]="pending()" (click)="close()">
          Volver
        </button>
        <button type="button" class="btn btn--danger" [disabled]="pending()" (click)="submit()">
          {{ pending() ? 'Cancelando…' : 'Cancelar negociación' }}
        </button>
      </footer>
    </dialog>
  `,
})
export class CancelDialog {
  readonly negotiationId = input.required<number>();
  readonly totalNet = input.required<number>();
  /** Exito o rechazo de negocio; el dialogo se cierra despues. */
  readonly finished = output<CancelOutcome>();
  readonly closed = output<void>();

  private readonly cancellations = inject(CancelService);
  private readonly destroyRef = inject(DestroyRef);
  private readonly dialog = viewChild.required<ElementRef<HTMLDialogElement>>('dialog');

  /** RN-18: una clave por apertura del dialogo. */
  private readonly idempotencyKey = crypto.randomUUID();

  protected readonly pending = signal(false);
  protected readonly error = signal<string | null>(null);

  constructor() {
    afterNextRender(() => {
      const dialog = this.dialog().nativeElement;
      if (!dialog.open) dialog.showModal();
    });
  }

  protected submit(): void {
    if (this.pending()) return;
    this.pending.set(true);
    this.error.set(null);
    this.cancellations
      .cancel(this.negotiationId(), this.idempotencyKey)
      .pipe(
        finalize(() => this.pending.set(false)),
        takeUntilDestroyed(this.destroyRef),
      )
      .subscribe((outcome) => {
        if (outcome.kind === 'retry') {
          this.error.set(this.cancellations.message(outcome));
          return;
        }
        this.finished.emit(outcome);
        this.close();
      });
  }

  protected onEscape(event: Event): void {
    if (this.pending()) event.preventDefault();
  }

  protected close(): void {
    const dialog = this.dialog().nativeElement;
    if (dialog.open) dialog.close();
    else this.closed.emit();
  }
}
