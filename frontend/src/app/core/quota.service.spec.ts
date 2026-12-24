import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { QuotaService } from './quota.service';

const QUOTA = {
  payerId: 'P-001',
  limit: '50000.00',
  reserved: '2006.00',
  used: '0.00',
  available: '47994.00',
};

describe('QuotaService (RF-07, RF-F6)', () => {
  let service: QuotaService;
  let http: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    service = TestBed.inject(QuotaService);
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => http.verify());

  it('consulta GET /available_quota y guarda la respuesta tal cual', () => {
    service.load();
    expect(service.loading()).toBe(true);

    const req = http.expectOne('/available_quota');
    expect(req.request.method).toBe('GET');
    expect(req.request.headers.has('Idempotency-Key')).toBe(false);
    req.flush(QUOTA);

    expect(service.quota()).toEqual(QUOTA);
    expect(service.loading()).toBe(false);
    expect(service.error()).toBeNull();
  });

  it('conserva el ultimo cupo si un refresco falla y expone el mensaje del backend', () => {
    service.load();
    http.expectOne('/available_quota').flush(QUOTA);

    service.refresh();
    http
      .expectOne('/available_quota')
      .flush(
        { code: 'PayerNotFound', message: 'No hay un pagador registrado' },
        { status: 404, statusText: 'Not Found' },
      );

    expect(service.quota()).toEqual(QUOTA);
    expect(service.error()).toBe('No hay un pagador registrado');
  });

  it('load descarta el cupo anterior (otra sesion)', () => {
    service.load();
    http.expectOne('/available_quota').flush(QUOTA);

    service.load();
    expect(service.quota()).toBeNull();
    http.expectOne('/available_quota').flush(QUOTA);
  });

  it('refreshIfLoaded no consulta si nadie cargo el cupo', () => {
    service.refreshIfLoaded();
    http.expectNone('/available_quota');
  });
});
