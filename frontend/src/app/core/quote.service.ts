import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable, catchError, of, throwError } from 'rxjs';
import { QuoteInvoicesResponse } from './api';

export const IDEMPOTENCY_HEADER = 'Idempotency-Key';

/** RF-F3: cotiza un lote de facturas en el backend. */
@Injectable({ providedIn: 'root' })
export class QuoteService {
  private readonly http = inject(HttpClient);

  /** RN-18: cada intento de escritura necesita su propia clave (UUID). */
  newIdempotencyKey(): string {
    return crypto.randomUUID();
  }

  /**
   * RN-19: solo se envian los codigos de las facturas. Un 422 con `result: "failed"` es una respuesta
   * de negocio (RN-09) y se entrega como resultado; cualquier otro error se propaga.
   */
  quote(invoices: string[], idempotencyKey: string): Observable<QuoteInvoicesResponse> {
    return this.http
      .post<QuoteInvoicesResponse>(
        '/quote_invoices',
        { invoices },
        { headers: { [IDEMPOTENCY_HEADER]: idempotencyKey } },
      )
      .pipe(
        catchError((error: unknown) => {
          if (
            error instanceof HttpErrorResponse &&
            error.status === 422 &&
            (error.error as Partial<QuoteInvoicesResponse> | null)?.result === 'failed'
          ) {
            return of(error.error as QuoteInvoicesResponse);
          }
          return throwError(() => error);
        }),
      );
  }
}
