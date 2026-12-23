import { TestBed } from '@angular/core/testing';
import { HttpErrorResponse, provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { QuoteInvoicesResponse } from './api';
import { QuoteService } from './quote.service';

describe('QuoteService', () => {
  let service: QuoteService;
  let http: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    service = TestBed.inject(QuoteService);
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => http.verify());

  it('envia solo los codigos de las facturas con la Idempotency-Key (RN-18, RN-19)', () => {
    let result: QuoteInvoicesResponse | undefined;
    service.quote(['INV-002', 'INV-003'], 'clave-1').subscribe((r) => (result = r));

    const req = http.expectOne('/quote_invoices');
    expect(req.request.method).toBe('POST');
    expect(req.request.body).toEqual({ invoices: ['INV-002', 'INV-003'] });
    expect(req.request.headers.get('Idempotency-Key')).toBe('clave-1');
    req.flush({ result: 'ok', invoices: [] }, { status: 201, statusText: 'Created' });

    expect(result?.result).toBe('ok');
  });

  it('entrega el 422 "failed" como resultado de negocio (RN-09)', () => {
    let result: QuoteInvoicesResponse | undefined;
    service.quote(['INV-005'], 'k').subscribe((r) => (result = r));

    const body = {
      result: 'failed',
      invoices: [
        { invoice: 'INV-005', errors: [{ code: 'TERM_TOO_SHORT', message: 'Plazo corto.' }] },
      ],
    };
    http
      .expectOne('/quote_invoices')
      .flush(body, { status: 422, statusText: 'Unprocessable Entity' });

    expect(result).toEqual(body);
  });

  it('propaga los demas errores', () => {
    let error: unknown;
    service.quote(['INV-001'], 'k').subscribe({ error: (e: unknown) => (error = e) });

    http
      .expectOne('/quote_invoices')
      .flush(
        { code: 'IdempotencyKeyReused', message: 'Clave reusada' },
        { status: 422, statusText: 'Unprocessable Entity' },
      );

    expect(error).toBeInstanceOf(HttpErrorResponse);
  });

  it('genera una clave UUID distinta en cada intento', () => {
    const a = service.newIdempotencyKey();
    const b = service.newIdempotencyKey();
    expect(a).toMatch(/^[0-9a-f-]{36}$/);
    expect(a).not.toBe(b);
  });
});
