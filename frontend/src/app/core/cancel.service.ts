import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable, catchError, map, of, tap } from 'rxjs';
import { ErrorResponse, NegotiationActionResponse, backendMessage } from './api';
import { IDEMPOTENCY_HEADER } from './quote.service';
import { QuotaService } from './quota.service';

/** Codigo del backend cuando la negociacion ya no esta en CONFIRMED (RN-13). */
export const INVALID_TRANSITION = 'InvalidTransition';

/** Mensaje para el proveedor cuando el desembolso empezo antes de que llegara la cancelacion. */
export const PAYMENT_STARTED_MESSAGE = 'El pago ya comenzó y no se puede cancelar.';

/**
 * Resultado de una cancelacion:
 * - `ok`: la negociacion quedo CANCELLED y se liberaron el cupo y las facturas.
 * - `rejected`: rechazo de negocio (ya no esta en CONFIRMED, no existe, sin permiso, etc.). Repetir no sirve.
 * - `retry`: no se sabe si se proceso (red, 5xx, sesion vencida). Repetir con la misma clave no duplica nada.
 */
export type CancelOutcome =
  | { kind: 'ok'; res: NegotiationActionResponse }
  | { kind: 'rejected'; code: string; message: string }
  | { kind: 'retry'; message: string };

/**
 * RF-06: el proveedor cancela una negociacion suya en CONFIRMED.
 * <p>
 * RN-18: la clave la crea quien abre la confirmacion y la reutiliza en cada reintento (ver CancelDialog); asi
 * repetir tras una falla de red devuelve la respuesta guardada sin efectos nuevos. RN-19: solo se envia el id; el
 * backend decide si el usuario puede cancelar.
 * </p>
 */
@Injectable({ providedIn: 'root' })
export class CancelService {
  private readonly http = inject(HttpClient);
  private readonly quota = inject(QuotaService);

  /** Nunca termina en error: todo se entrega como {@link CancelOutcome}. */
  cancel(negotiationId: number, idempotencyKey: string): Observable<CancelOutcome> {
    return this.http
      .post<NegotiationActionResponse>(`/negotiations/${negotiationId}/cancel`, null, {
        headers: { [IDEMPOTENCY_HEADER]: idempotencyKey },
      })
      .pipe(
        map((res): CancelOutcome => ({ kind: 'ok', res })),
        catchError((err: unknown) => of(toOutcome(err))),
        // RF-F6: cancelar libera cupo; la barra lo refleja.
        tap((outcome) => {
          if (outcome.kind === 'ok') this.quota.refreshIfLoaded();
        }),
      );
  }

  /** Texto del resultado para el banner de la pagina. */
  message(outcome: CancelOutcome): string {
    switch (outcome.kind) {
      case 'ok':
        return 'Negociación cancelada. Se liberaron el cupo y las facturas.';
      case 'rejected':
        return outcome.code === INVALID_TRANSITION ? PAYMENT_STARTED_MESSAGE : outcome.message;
      case 'retry':
        return `${outcome.message} Puede intentarlo de nuevo: no se duplicará.`;
    }
  }
}

function toOutcome(err: unknown): CancelOutcome {
  if (!(err instanceof HttpErrorResponse)) return { kind: 'retry', message: backendMessage(err) };
  if (err.status === 0 || err.status >= 500 || err.status === 401)
    return { kind: 'retry', message: backendMessage(err) };
  const body = err.error as Partial<ErrorResponse> | null;
  return { kind: 'rejected', code: body?.code ?? '', message: backendMessage(err) };
}
