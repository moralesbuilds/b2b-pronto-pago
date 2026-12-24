import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { Injectable, inject, signal } from '@angular/core';
import { Router } from '@angular/router';
import { EMPTY, Observable, catchError, finalize, map, of } from 'rxjs';
import {
  ConfirmQuoteResponse,
  ErrorResponse,
  NegotiationDetail,
  QuotedInvoice,
  backendMessage,
} from './api';
import { IDEMPOTENCY_HEADER } from './quote.service';
import { QuotaService } from './quota.service';

/** Prefijo de la clave de idempotencia guardada en sessionStorage: `confirm:{negotiationId}`. */
export const CONFIRM_KEY_PREFIX = 'confirm:';

/** Codigo con el que el backend indica que la misma clave aun se esta procesando. */
export const REQUEST_IN_PROGRESS = 'REQUEST_IN_PROGRESS';

/**
 * Resultado de confirmar:
 * - `ok`: la negociacion quedo CONFIRMED.
 * - `failed`: 422 con el motivo por factura; no se reservo nada.
 * - `rejected`: otro rechazo de negocio (vencida, ya no esta en QUOTED, sin cupo, etc.).
 * - `retry`: no se sabe si se proceso (red, 5xx, en curso); la clave se conserva para reintentar.
 */
export type ConfirmOutcome =
  | { kind: 'ok'; res: ConfirmQuoteResponse }
  | { kind: 'failed'; res: ConfirmQuoteResponse }
  | { kind: 'rejected'; code: string; message: string }
  | { kind: 'retry'; message: string };

/**
 * RF-F4: confirma una cotizacion sin duplicarla (doble clic, recarga o reintento tras falla de red).
 * <p>
 * RN-18: una clave por confirmacion, creada antes del primer envio y guardada en sessionStorage como
 * `confirm:{negotiationId}`. Ante falla de red, 5xx o REQUEST_IN_PROGRESS se conserva y el reintento usa la misma,
 * asi el backend devuelve la respuesta guardada sin efectos nuevos. Ante el exito o un rechazo de negocio se borra.
 * </p>
 * RN-19: solo se envia el id de la negociacion; montos, tasas y estado los pone el backend.
 */
@Injectable({ providedIn: 'root' })
export class ConfirmService {
  private readonly http = inject(HttpClient);
  private readonly router = inject(Router);
  private readonly quota = inject(QuotaService);

  private readonly pendingIds = signal<ReadonlySet<number>>(new Set());
  /** Negociaciones con una solicitud en curso (confirmacion o consulta al recargar). */
  readonly pending = this.pendingIds.asReadonly();

  isPending(negotiationId: number): boolean {
    return this.pendingIds().has(negotiationId);
  }

  /**
   * Envia la confirmacion. Si ya hay una solicitud en curso para la negociacion no envia nada (completa sin valor).
   * Nunca termina en error: todo se entrega como {@link ConfirmOutcome}.
   */
  confirm(negotiationId: number): Observable<ConfirmOutcome> {
    if (this.isPending(negotiationId)) return EMPTY;
    const key = this.keyFor(negotiationId);
    this.setPending(negotiationId, true);

    return this.http
      .post<ConfirmQuoteResponse>(
        '/confirm_quote',
        { negotiationId },
        { headers: { [IDEMPOTENCY_HEADER]: key } },
      )
      .pipe(
        map((res): ConfirmOutcome => ({ kind: 'ok', res })),
        catchError((err: unknown) => of(this.toOutcome(err))),
        map((outcome) => {
          if (outcome.kind !== 'retry') this.forgetKey(negotiationId);
          // RF-F6: al confirmar (o si el backend dice que no hay cupo) la barra muestra el cupo actualizado.
          if (
            outcome.kind === 'ok' ||
            (outcome.kind === 'rejected' && outcome.code === 'InsufficientQuota')
          )
            this.quota.refreshIfLoaded();
          return outcome;
        }),
        finalize(() => this.setPending(negotiationId, false)),
      );
  }

  /**
   * Al recargar: por cada confirmacion que quedo sin respuesta se consulta primero la negociacion. Si ya no esta en
   * QUOTED (se confirmo o vencio) se borra la clave y se va al detalle; si no existe se borra la clave; si sigue en
   * QUOTED se conserva para que el reintento use la misma.
   */
  resumePending(): void {
    for (const negotiationId of this.storedIds()) {
      if (this.isPending(negotiationId)) continue;
      this.setPending(negotiationId, true);
      this.http
        .get<NegotiationDetail>(`/negotiations/${negotiationId}`)
        .pipe(finalize(() => this.setPending(negotiationId, false)))
        .subscribe({
          next: (detail) => {
            if (detail.status === 'QUOTED') return;
            this.forgetKey(negotiationId);
            void this.router.navigate(['/negociaciones', negotiationId]);
          },
          error: (err: unknown) => {
            if (err instanceof HttpErrorResponse && err.status === 404)
              this.forgetKey(negotiationId);
          },
        });
    }
  }

  /** Texto del resultado para el banner y el lector de pantalla. */
  message(outcome: ConfirmOutcome): string {
    switch (outcome.kind) {
      case 'ok':
        return 'Cotización confirmada. El desembolso quedó programado.';
      case 'failed': {
        const reasons = outcome.res.invoices
          .filter((line) => (line.errors?.length ?? 0) > 0)
          .map(invoiceReasons)
          .join(' ');
        return `No se confirmó la cotización; no se reservó nada. ${reasons}`.trim();
      }
      case 'rejected':
        return outcome.message;
      case 'retry':
        return `${outcome.message} Puede reintentar: la confirmación no se duplicará.`;
    }
  }

  /** La clave guardada de la negociacion o una nueva, que se guarda antes del primer envio. */
  private keyFor(negotiationId: number): string {
    const storageKey = CONFIRM_KEY_PREFIX + negotiationId;
    const stored = readStorage(storageKey);
    if (stored) return stored;
    const key = crypto.randomUUID();
    writeStorage(storageKey, key);
    return key;
  }

  private forgetKey(negotiationId: number): void {
    removeStorage(CONFIRM_KEY_PREFIX + negotiationId);
  }

  private storedIds(): number[] {
    const ids: number[] = [];
    try {
      for (let i = 0; i < sessionStorage.length; i++) {
        const name = sessionStorage.key(i);
        if (!name?.startsWith(CONFIRM_KEY_PREFIX)) continue;
        const id = Number(name.substring(CONFIRM_KEY_PREFIX.length));
        if (Number.isSafeInteger(id) && id > 0) ids.push(id);
      }
    } catch {
      // Sin sessionStorage no hay nada que retomar.
    }
    return ids;
  }

  private toOutcome(err: unknown): ConfirmOutcome {
    if (!(err instanceof HttpErrorResponse)) {
      return { kind: 'retry', message: backendMessage(err) };
    }
    const body = err.error as Partial<ConfirmQuoteResponse & ErrorResponse> | null;
    if (err.status === 422 && body?.result === 'failed') {
      return { kind: 'failed', res: body as ConfirmQuoteResponse };
    }
    // Sin respuesta, error del servidor, la misma clave aun en proceso o sesion vencida: no se sabe si se proceso.
    if (
      err.status === 0 ||
      err.status >= 500 ||
      err.status === 401 ||
      body?.code === REQUEST_IN_PROGRESS
    ) {
      return { kind: 'retry', message: backendMessage(err) };
    }
    return { kind: 'rejected', code: body?.code ?? '', message: backendMessage(err) };
  }

  private setPending(negotiationId: number, pending: boolean): void {
    this.pendingIds.update((ids) => {
      const next = new Set(ids);
      if (pending) next.add(negotiationId);
      else next.delete(negotiationId);
      return next;
    });
  }
}

function invoiceReasons(line: QuotedInvoice): string {
  return `${line.invoice}: ${(line.errors ?? []).map((e) => e.message).join(' ')}`;
}

// sessionStorage puede no estar disponible (modo privado estricto); en ese caso se pierde la clave al recargar.
const memoryStorage = new Map<string, string>();

function readStorage(name: string): string | null {
  try {
    return sessionStorage.getItem(name);
  } catch {
    return memoryStorage.get(name) ?? null;
  }
}

function writeStorage(name: string, value: string): void {
  try {
    sessionStorage.setItem(name, value);
  } catch {
    memoryStorage.set(name, value);
  }
}

function removeStorage(name: string): void {
  try {
    sessionStorage.removeItem(name);
  } catch {
    memoryStorage.delete(name);
  }
}
