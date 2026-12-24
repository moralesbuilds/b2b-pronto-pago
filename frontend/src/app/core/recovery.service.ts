import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { Injectable, inject, signal } from '@angular/core';
import { EMPTY, Observable, catchError, finalize, map, of } from 'rxjs';
import { ErrorResponse, NegotiationActionResponse, backendMessage } from './api';
import { IDEMPOTENCY_HEADER } from './quote.service';
import { QuotaService } from './quota.service';

/** RF-09: acciones del operador sobre una negociacion en DISBURSEMENT_FAILED. */
export type RecoveryAction = 'retry' | 'close';

/**
 * Resultado de una accion:
 * - `ok`: la negociacion paso a DISBURSING (reintentar) o a CLOSED (cerrar).
 * - `rejected`: rechazo de negocio (ya no esta en DISBURSEMENT_FAILED, no existe, sin permiso, etc.).
 * - `retry`: no se sabe si se proceso (red, 5xx); la clave se conserva para que repetir no duplique la accion.
 */
export type RecoveryOutcome =
  | { kind: 'ok'; res: NegotiationActionResponse }
  | { kind: 'rejected'; code: string; message: string }
  | { kind: 'retry'; message: string };

/**
 * RF-09: el operador reintenta el desembolso o cierra una negociacion con desembolso fallido.
 * <p>
 * RN-18: una clave por accion y negociacion, creada antes del primer envio. Ante falla de red o 5xx se conserva y
 * repetir la accion usa la misma, asi el backend devuelve la respuesta guardada sin efectos nuevos. Ante el exito
 * o un rechazo de negocio se descarta. Las claves viven en memoria mientras la aplicacion esta abierta; tras recargar
 * la pagina el backend igual evita el doble efecto, porque la segunda accion encuentra la negociacion en otro estado.
 * </p>
 * RN-19: solo se envia el id; el backend decide si el usuario es operador.
 */
@Injectable({ providedIn: 'root' })
export class RecoveryService {
  private readonly http = inject(HttpClient);
  private readonly quota = inject(QuotaService);
  private readonly keys = new Map<string, string>();

  private readonly pendingIds = signal<ReadonlySet<number>>(new Set());
  /** Negociaciones con una accion en curso. */
  readonly pending = this.pendingIds.asReadonly();

  isPending(negotiationId: number): boolean {
    return this.pendingIds().has(negotiationId);
  }

  /**
   * Envia la accion. Si ya hay una en curso para la negociacion no envia nada (completa sin valor).
   * Nunca termina en error: todo se entrega como {@link RecoveryOutcome}.
   */
  run(action: RecoveryAction, negotiationId: number): Observable<RecoveryOutcome> {
    if (this.isPending(negotiationId)) return EMPTY;
    const name = `${action}:${negotiationId}`;
    let key = this.keys.get(name);
    if (!key) {
      key = crypto.randomUUID();
      this.keys.set(name, key);
    }
    this.setPending(negotiationId, true);

    return this.http
      .post<NegotiationActionResponse>(`/negotiations/${negotiationId}/${action}`, null, {
        headers: { [IDEMPOTENCY_HEADER]: key },
      })
      .pipe(
        map((res): RecoveryOutcome => ({ kind: 'ok', res })),
        catchError((err: unknown) => of(toOutcome(err))),
        map((outcome) => {
          if (outcome.kind !== 'retry') this.keys.delete(name);
          // RF-F6: al cerrar se libera cupo; la barra lo refleja.
          if (outcome.kind === 'ok' && action === 'close') this.quota.refreshIfLoaded();
          return outcome;
        }),
        finalize(() => this.setPending(negotiationId, false)),
      );
  }

  /** Texto del resultado para el banner y el lector de pantalla. */
  message(action: RecoveryAction, outcome: RecoveryOutcome): string {
    switch (outcome.kind) {
      case 'ok':
        return action === 'retry'
          ? 'Desembolso reintentado. El pago quedó programado.'
          : 'Negociación cerrada. Se liberaron el cupo y las facturas.';
      case 'rejected':
        return outcome.message;
      case 'retry':
        return `${outcome.message} Puede repetir la acción: no se duplicará.`;
    }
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

function toOutcome(err: unknown): RecoveryOutcome {
  if (!(err instanceof HttpErrorResponse)) return { kind: 'retry', message: backendMessage(err) };
  // Sin respuesta, error del servidor o sesion vencida: no se sabe si se proceso.
  if (err.status === 0 || err.status >= 500 || err.status === 401)
    return { kind: 'retry', message: backendMessage(err) };
  const body = err.error as Partial<ErrorResponse> | null;
  return { kind: 'rejected', code: body?.code ?? '', message: backendMessage(err) };
}
