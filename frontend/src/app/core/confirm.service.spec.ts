import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Router, provideRouter } from '@angular/router';
import { ConfirmOutcome, ConfirmService } from './confirm.service';
import { QuotaService } from './quota.service';

describe('ConfirmService (RF-F4, RN-18)', () => {
  let service: ConfirmService;
  let http: HttpTestingController;

  const storedKey = (id: number) => sessionStorage.getItem(`confirm:${id}`);

  function send(id = 5): ConfirmOutcome[] {
    const outcomes: ConfirmOutcome[] = [];
    service.confirm(id).subscribe((o) => outcomes.push(o));
    return outcomes;
  }

  beforeEach(() => {
    sessionStorage.clear();
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])],
    });
    service = TestBed.inject(ConfirmService);
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => {
    http.verify();
    sessionStorage.clear();
  });

  it('guarda la clave antes de enviar y envia solo el id con la Idempotency-Key (RN-18, RN-19)', () => {
    const outcomes = send();

    const key = storedKey(5);
    expect(key).toMatch(/^[0-9a-f-]{36}$/);
    const req = http.expectOne('/confirm_quote');
    expect(req.request.method).toBe('POST');
    expect(req.request.body).toEqual({ negotiationId: 5 });
    expect(req.request.headers.get('Idempotency-Key')).toBe(key);
    expect(service.isPending(5)).toBe(true);

    req.flush(
      { result: 'ok', negotiationId: 5, invoices: [], status: 'CONFIRMED' },
      { status: 202, statusText: 'Accepted' },
    );

    expect(outcomes.map((o) => o.kind)).toEqual(['ok']);
    expect(storedKey(5)).toBeNull();
    expect(service.isPending(5)).toBe(false);
  });

  it('no envia otra solicitud mientras hay una en curso (doble clic)', () => {
    send();
    const second = send();

    http.expectOne('/confirm_quote').flush({ result: 'ok', negotiationId: 5, invoices: [] });
    expect(second).toEqual([]);
  });

  it('conserva la clave y la reusa tras una falla de red, un 5xx o REQUEST_IN_PROGRESS', () => {
    send();
    const key = storedKey(5);
    http.expectOne('/confirm_quote').error(new ProgressEvent('error'), { status: 0 });
    expect(storedKey(5)).toBe(key);

    send();
    let req = http.expectOne('/confirm_quote');
    expect(req.request.headers.get('Idempotency-Key')).toBe(key);
    req.flush(null, { status: 503, statusText: 'Service Unavailable' });
    expect(storedKey(5)).toBe(key);

    const outcomes = send();
    req = http.expectOne('/confirm_quote');
    expect(req.request.headers.get('Idempotency-Key')).toBe(key);
    req.flush(
      { code: 'REQUEST_IN_PROGRESS', message: 'En proceso' },
      { status: 409, statusText: 'Conflict' },
    );
    expect(outcomes[0].kind).toBe('retry');
    expect(storedKey(5)).toBe(key);
  });

  it('borra la clave ante un rechazo de negocio', () => {
    const outcomes = send();
    http
      .expectOne('/confirm_quote')
      .flush(
        { code: 'QuoteExpired', message: 'La cotizacion vencio; cotice de nuevo' },
        { status: 409, statusText: 'Conflict' },
      );

    expect(outcomes[0]).toEqual({
      kind: 'rejected',
      code: 'QuoteExpired',
      message: 'La cotizacion vencio; cotice de nuevo',
    });
    expect(storedKey(5)).toBeNull();
  });

  it('entrega el 422 "failed" con los motivos por factura y borra la clave', () => {
    const outcomes = send();
    http.expectOne('/confirm_quote').flush(
      {
        result: 'failed',
        negotiationId: 5,
        invoices: [
          { invoice: 'INV-002', errors: [{ code: 'NOT_AVAILABLE', message: 'No disponible.' }] },
        ],
      },
      { status: 422, statusText: 'Unprocessable Entity' },
    );

    expect(outcomes[0].kind).toBe('failed');
    expect(service.message(outcomes[0])).toContain('INV-002: No disponible.');
    expect(storedKey(5)).toBeNull();
  });

  it('al recargar consulta la negociacion y va al detalle si ya no esta en QUOTED', () => {
    sessionStorage.setItem('confirm:5', 'clave');
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);

    service.resumePending();
    expect(service.isPending(5)).toBe(true);
    http.expectOne('/negotiations/5').flush({ id: 5, status: 'CONFIRMED' });

    expect(storedKey(5)).toBeNull();
    expect(navigate).toHaveBeenCalledWith(['/negociaciones', 5]);
    expect(service.isPending(5)).toBe(false);
  });

  it('al recargar conserva la clave si la negociacion sigue en QUOTED', () => {
    sessionStorage.setItem('confirm:5', 'clave');
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate');

    service.resumePending();
    http.expectOne('/negotiations/5').flush({ id: 5, status: 'QUOTED' });

    expect(storedKey(5)).toBe('clave');
    expect(navigate).not.toHaveBeenCalled();

    send();
    expect(http.expectOne('/confirm_quote').request.headers.get('Idempotency-Key')).toBe('clave');
    http.expectNone('/confirm_quote');
  });

  it('refresca la barra de cupo al confirmar, si ya se habia cargado (RF-F6)', () => {
    const quota = TestBed.inject(QuotaService);
    quota.load();
    http.expectOne('/available_quota').flush(quotaBody('50000.00'));

    send();
    http
      .expectOne('/confirm_quote')
      .flush(
        { result: 'ok', negotiationId: 5, invoices: [] },
        { status: 202, statusText: 'Accepted' },
      );

    http.expectOne('/available_quota').flush(quotaBody('47994.00'));
    expect(quota.quota()?.available).toBe('47994.00');
  });

  it('refresca la barra de cupo si el backend rechaza por cupo insuficiente', () => {
    const quota = TestBed.inject(QuotaService);
    quota.load();
    http.expectOne('/available_quota').flush(quotaBody('500.00'));

    send();
    http
      .expectOne('/confirm_quote')
      .flush(
        { code: 'InsufficientQuota', message: 'Sin cupo' },
        { status: 422, statusText: 'Unprocessable Entity' },
      );

    http.expectOne('/available_quota').flush(quotaBody('100.00'));
    expect(quota.quota()?.available).toBe('100.00');
  });

  it('no consulta el cupo si ninguna barra lo cargo', () => {
    send();
    http.expectOne('/confirm_quote').flush({ result: 'ok', negotiationId: 5, invoices: [] });
    http.expectNone('/available_quota');
  });
});

function quotaBody(available: string) {
  return { payerId: 'P-001', limit: '50000.00', reserved: '0.00', used: '0.00', available };
}
