import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { signal } from '@angular/core';
import { of } from 'rxjs';
import { AuthService, UserRole } from '../core/auth.service';
import { NegotiationDetail as Detail } from '../core/api';
import { POLL_INTERVAL_MS } from '../core/negotiations';
import { NegotiationDetail } from './negotiation-detail';

function detail(status: Detail['status']): Detail {
  return {
    id: 7,
    status,
    payer: 'P-001',
    valueDate: '2026-03-02',
    totalAmount: 2500.5,
    totalDiscount: 18.75,
    totalCommission: 12.5,
    totalNet: 2469.25,
    quotedAt: '2026-03-02T10:00:00-05:00',
    expiresAt: '2026-03-02T10:15:00-05:00',
    invoices: [
      {
        invoice: 'INV-001',
        amount: 2500.5,
        dueDate: '2026-04-01',
        termDays: 30,
        annualRate: 0.09,
        discount: 18.75,
        commission: 12.5,
        net: 2469.25,
      },
    ],
    events: [
      {
        id: 2,
        eventType: 'STATUS_CHANGED',
        fromStatus: 'QUOTED',
        toStatus: 'CONFIRMED',
        actor: 'SUPPLIER',
        occurredAt: '2026-03-02T10:05:00-05:00',
        correlationId: 'b',
      },
      {
        id: 1,
        eventType: 'STATUS_CHANGED',
        fromStatus: null,
        toStatus: 'QUOTED',
        actor: 'SUPPLIER',
        occurredAt: '2026-03-02T10:00:00-05:00',
        correlationId: 'a',
      },
    ],
  };
}

describe('NegotiationDetail: detalle (RF-F5)', () => {
  let fixture: ComponentFixture<NegotiationDetail>;
  let http: HttpTestingController;
  let el: HTMLElement;

  function render(): void {
    TestBed.tick();
    fixture.detectChanges();
  }

  beforeEach(() => {
    vi.useFakeTimers();
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideRouter([]),
        {
          provide: ActivatedRoute,
          useValue: { paramMap: of(convertToParamMap({ negotiationId: '7' })) },
        },
      ],
    });
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(NegotiationDetail);
    el = fixture.nativeElement;
    render();
    vi.advanceTimersByTime(0);
  });

  afterEach(() => {
    http.verify();
    vi.useRealTimers();
  });

  it('muestra valores, facturas y la linea de tiempo', () => {
    http.expectOne('/negotiations/7').flush(detail('CONFIRMED'));
    render();

    expect(el.querySelector('h1')!.textContent).toContain('Negociación #7');
    expect(el.querySelector('.detail-header .badge')!.textContent).toContain('Confirmado');
    expect(el.querySelector('.detail-summary')!.textContent).toContain('$2,469.25');
    expect(el.querySelector('tbody')!.textContent).toContain('INV-001');
    expect(el.querySelector('tbody')!.textContent).toContain('9.00%');

    const events = Array.from(el.querySelectorAll('.timeline__item')).map((li) => li.textContent!);
    expect(events[0]).toContain('Cambio de estado');
    expect(events[0]).toContain('Se cambió de Cotizado a Confirmado.');
    expect(events[0]).toContain('Proveedor');
    expect(events[0]).toContain('2026-03-02 10:05');
    expect(events[1]).toContain('Negociación creada');
    expect(el.querySelector('a.back-link')!.getAttribute('href')).toBe('/negociaciones');
  });

  it('consulta cada 3 segundos y se detiene al llegar a un estado final', () => {
    http.expectOne('/negotiations/7').flush(detail('DISBURSING'));
    render();

    vi.advanceTimersByTime(POLL_INTERVAL_MS);
    http.expectOne('/negotiations/7').flush(detail('DISBURSED'));
    render();
    expect(el.querySelector('.detail-header .badge')!.textContent).toContain('Desembolsado');

    vi.advanceTimersByTime(POLL_INTERVAL_MS * 3);
    http.expectNone('/negotiations/7');
  });

  it('no vuelve a consultar si la negociacion ya esta en un estado final', () => {
    http.expectOne('/negotiations/7').flush(detail('EXPIRED'));
    render();

    vi.advanceTimersByTime(POLL_INTERVAL_MS * 2);
    http.expectNone('/negotiations/7');
    expect(el.textContent).toContain('estado final');
  });

  it('muestra el 404 del backend y deja de consultar', () => {
    http
      .expectOne('/negotiations/7')
      .flush(
        { code: 'NegotiationNotFound', message: 'La negociacion no existe' },
        { status: 404, statusText: 'Not Found' },
      );
    render();

    expect(el.querySelector('[role="alert"]')!.textContent).toContain('La negociacion no existe');
    vi.advanceTimersByTime(POLL_INTERVAL_MS * 2);
    http.expectNone('/negotiations/7');
  });

  it('sigue consultando tras un error transitorio', () => {
    http
      .expectOne('/negotiations/7')
      .flush(null, { status: 503, statusText: 'Service Unavailable' });
    render();
    expect(el.querySelector('[role="alert"]')).not.toBeNull();

    vi.advanceTimersByTime(POLL_INTERVAL_MS);
    http.expectOne('/negotiations/7').flush(detail('QUOTED'));
    render();
    expect(el.querySelector('[role="alert"]')).toBeNull();
    expect(el.textContent).toContain('vence a los 15 minutos');
  });
});

describe('NegotiationDetail: confirmar (RF-F4)', () => {
  let fixture: ComponentFixture<NegotiationDetail>;
  let http: HttpTestingController;
  let el: HTMLElement;

  const confirmButton = () =>
    el.querySelector<HTMLButtonElement>('.detail-summary__actions button');

  function render(): void {
    TestBed.tick();
    fixture.detectChanges();
  }

  function setup(role: UserRole): void {
    vi.useFakeTimers();
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideRouter([]),
        { provide: AuthService, useValue: { user: signal({ username: 'u', name: 'U', role }) } },
        {
          provide: ActivatedRoute,
          useValue: { paramMap: of(convertToParamMap({ negotiationId: '7' })) },
        },
      ],
    });
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(NegotiationDetail);
    el = fixture.nativeElement;
    render();
    vi.advanceTimersByTime(0);
  }

  afterEach(() => {
    http.verify();
    vi.useRealTimers();
    sessionStorage.clear();
  });

  it('un operador no ve el boton', () => {
    setup('OPERATOR');
    http.expectOne('/negotiations/7').flush(detail('QUOTED'));
    render();
    expect(confirmButton()).toBeNull();
  });

  it('no se muestra si la negociacion no esta en QUOTED', () => {
    setup('SUPPLIER');
    http.expectOne('/negotiations/7').flush(detail('CONFIRMED'));
    render();
    expect(confirmButton()).toBeNull();
  });

  it('confirma, deshabilita el boton mientras espera y consulta de nuevo', () => {
    setup('SUPPLIER');
    http.expectOne('/negotiations/7').flush(detail('QUOTED'));
    render();

    confirmButton()!.click();
    render();
    expect(confirmButton()!.disabled).toBe(true);
    expect(confirmButton()!.textContent).toContain('Confirmando');

    http
      .expectOne('/confirm_quote')
      .flush(
        { result: 'ok', negotiationId: 7, invoices: [] },
        { status: 202, statusText: 'Accepted' },
      );
    http.expectOne('/negotiations/7').flush(detail('CONFIRMED'));
    render();

    expect(confirmButton()).toBeNull();
    expect(el.querySelector('.banner--success')!.textContent).toContain('Cotización confirmada');
    expect(el.querySelector('[aria-live]')!.textContent).toContain('Confirmado');
  });

  it('tras una falla de red conserva la clave y el reintento la reusa', () => {
    setup('SUPPLIER');
    http.expectOne('/negotiations/7').flush(detail('QUOTED'));
    render();

    confirmButton()!.click();
    const first = http.expectOne('/confirm_quote');
    const key = first.request.headers.get('Idempotency-Key');
    first.error(new ProgressEvent('error'), { status: 0 });
    http.expectOne('/negotiations/7').flush(detail('QUOTED'));
    render();
    expect(el.querySelector('[role="alert"]')!.textContent).toContain('Puede reintentar');

    confirmButton()!.click();
    expect(http.expectOne('/confirm_quote').request.headers.get('Idempotency-Key')).toBe(key);
  });
});
