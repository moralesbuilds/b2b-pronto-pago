import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { provideRouter } from '@angular/router';
import { NegotiationItem, NegotiationListResponse } from '../core/api';
import { AuthService, UserRole } from '../core/auth.service';
import { POLL_INTERVAL_MS } from '../core/negotiations';
import { Negotiations } from './negotiations';

function item(id: number, status: NegotiationItem['status'] = 'QUOTED'): NegotiationItem {
  return {
    id,
    supplier: 'Proveedor Andino Demo S.A.',
    status,
    valueDate: '2026-03-02',
    totalAmount: 2500.5,
    totalDiscount: 18.75,
    totalCommission: 12.5,
    totalNet: 2469.25,
    quotedAt: '2026-03-02T10:00:00-05:00',
    expiresAt: '2026-03-02T10:15:00-05:00',
  };
}

function page(items: NegotiationItem[], p = 1, pageSize = 20, totalItems = items.length) {
  const res: NegotiationListResponse = {
    page: p,
    pageSize,
    totalItems,
    totalPages: Math.ceil(totalItems / pageSize),
    items,
  };
  return res;
}

describe('Negotiations: lista (RF-F5)', () => {
  let fixture: ComponentFixture<Negotiations>;
  let http: HttpTestingController;
  let el: HTMLElement;

  const button = (text: string) =>
    Array.from(el.querySelectorAll<HTMLButtonElement>('button')).find(
      (b) => b.textContent?.trim() === text,
    )!;
  const headers = () =>
    Array.from(el.querySelectorAll('thead th')).map((th) => th.textContent!.trim());
  const expectList = (p: number, size: number, status: string | null = null) =>
    http.expectOne(
      (r) =>
        r.url === '/negotiations' &&
        r.params.get('page') === String(p) &&
        r.params.get('pageSize') === String(size) &&
        r.params.get('status') === status,
    );
  const statusFilter = () => el.querySelector<HTMLSelectElement>('#status-filter');
  function selectStatus(value: string): void {
    const select = statusFilter()!;
    select.value = value;
    select.dispatchEvent(new Event('change'));
    render();
    vi.advanceTimersByTime(0);
  }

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
      ],
    });
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(Negotiations);
    el = fixture.nativeElement;
    render();
    vi.advanceTimersByTime(0);
  }

  afterEach(() => {
    http.verify();
    vi.useRealTimers();
  });

  it('muestra las negociaciones del proveedor sin la columna Proveedor', () => {
    setup('SUPPLIER');
    expectList(1, 20).flush(page([item(7)]));
    render();

    expect(headers()).not.toContain('Proveedor');
    const text = el.querySelector('tbody')!.textContent!;
    expect(text).toContain('#7');
    expect(text).toContain('Cotizado');
    expect(text).toContain('$2,469.25');
    expect(text).toContain('2026-03-02 10:15');
    expect(el.querySelector('tbody a')!.getAttribute('href')).toBe('/negociaciones/7');
  });

  it('muestra la columna Proveedor a un operador', () => {
    setup('OPERATOR');
    expectList(1, 20).flush(page([item(7)]));
    render();

    expect(headers()).toContain('Proveedor');
    expect(el.querySelector('tbody')!.textContent).toContain('Proveedor Andino Demo S.A.');
  });

  it('consulta de nuevo cada 3 segundos y refleja el nuevo estado', () => {
    setup('SUPPLIER');
    expectList(1, 20).flush(page([item(7, 'QUOTED')]));
    render();

    vi.advanceTimersByTime(POLL_INTERVAL_MS);
    expectList(1, 20).flush(page([item(7, 'EXPIRED')]));
    render();

    expect(el.querySelector('tbody')!.textContent).toContain('Vencido');
  });

  it('pagina con anterior, siguiente y tamaño de pagina', () => {
    setup('SUPPLIER');
    expectList(1, 20).flush(page([item(1)], 1, 20, 45));
    render();

    expect(button('Anterior').disabled).toBe(true);
    button('Siguiente').click();
    render();
    vi.advanceTimersByTime(0);
    expectList(2, 20).flush(page([item(2)], 2, 20, 45));
    render();
    expect(el.textContent).toContain('Página 2 de 3');

    const select = el.querySelector<HTMLSelectElement>('#page-size')!;
    select.value = '50';
    select.dispatchEvent(new Event('change'));
    render();
    vi.advanceTimersByTime(0);
    expectList(1, 50).flush(page([item(1)], 1, 50, 45));
    render();
    expect(el.textContent).toContain('Página 1 de 1');
    expect(button('Siguiente').disabled).toBe(true);
  });

  it('muestra el mensaje del backend si falla', () => {
    setup('SUPPLIER');
    expectList(1, 20).flush(
      { code: 'UnauthorizedUser', message: 'El usuario no esta asociado a un proveedor' },
      { status: 403, statusText: 'Forbidden' },
    );
    render();

    expect(el.querySelector('[role="alert"]')!.textContent).toContain(
      'El usuario no esta asociado a un proveedor',
    );
  });

  describe('filtro por estado (RF-08)', () => {
    it('solo el operador ve el selector, con Todos y los ocho estados', () => {
      setup('SUPPLIER');
      expectList(1, 20).flush(page([item(7)]));
      render();
      expect(statusFilter()).toBeNull();

      fixture.destroy();
      TestBed.resetTestingModule();
      setup('OPERATOR');
      expectList(1, 20).flush(page([item(7)]));
      render();
      const options = Array.from(statusFilter()!.options).map((o) => o.textContent!.trim());
      expect(options).toEqual([
        'Todos',
        'Cotizado',
        'Confirmado',
        'En desembolso',
        'Desembolsado',
        'Desembolso fallido',
        'Cancelado',
        'Cerrado',
        'Vencido',
      ]);
    });

    it('envia el estado, vuelve a la pagina 1 y conserva el tamaño de pagina', () => {
      setup('OPERATOR');
      expectList(1, 20).flush(page([item(1)], 1, 20, 45));
      render();
      button('Siguiente').click();
      render();
      vi.advanceTimersByTime(0);
      expectList(2, 20).flush(page([item(2)], 2, 20, 45));
      render();

      selectStatus('EXPIRED');
      expectList(1, 20, 'EXPIRED').flush(page([item(3, 'EXPIRED')], 1, 20, 1));
      render();
      expect(el.textContent).toContain('Página 1 de 1');

      // El sondeo sigue usando el filtro.
      vi.advanceTimersByTime(POLL_INTERVAL_MS);
      expectList(1, 20, 'EXPIRED').flush(page([item(3, 'EXPIRED')], 1, 20, 1));

      selectStatus('');
      expectList(1, 20).flush(page([item(1)], 1, 20, 45));
    });

    it('indica cuando no hay negociaciones en el estado elegido y deja cambiar el filtro', () => {
      setup('OPERATOR');
      expectList(1, 20).flush(page([item(1)]));
      render();

      selectStatus('CLOSED');
      expectList(1, 20, 'CLOSED').flush(page([]));
      render();

      expect(el.textContent).toContain('No hay negociaciones en estado Cerrado.');
      expect(statusFilter()!.value).toBe('CLOSED');
    });
  });

  describe('confirmar (RF-F4)', () => {
    afterEach(() => sessionStorage.clear());

    it('solo un proveedor ve el boton, y solo en QUOTED', () => {
      setup('OPERATOR');
      expectList(1, 20).flush(page([item(7, 'QUOTED')]));
      render();
      expect(button('Confirmar')).toBeUndefined();
    });

    it('muestra el boton solo en las cotizaciones', () => {
      setup('SUPPLIER');
      expectList(1, 20).flush(page([item(7, 'QUOTED'), item(8, 'CONFIRMED')]));
      render();
      const rows = el.querySelectorAll('tbody tr');
      expect(rows[0].querySelector('button')?.textContent).toContain('Confirmar');
      expect(rows[1].querySelector('button')).toBeNull();
    });

    it('deshabilita el boton mientras confirma y refresca la lista al terminar', () => {
      setup('SUPPLIER');
      expectList(1, 20).flush(page([item(7, 'QUOTED')]));
      render();

      button('Confirmar').click();
      render();
      const confirming = button('Confirmando…');
      expect(confirming.disabled).toBe(true);
      confirming.click();

      const req = http.expectOne('/confirm_quote');
      expect(req.request.body).toEqual({ negotiationId: 7 });
      req.flush(
        { result: 'ok', negotiationId: 7, invoices: [] },
        { status: 202, statusText: 'Accepted' },
      );
      expectList(1, 20).flush(page([item(7, 'CONFIRMED')]));
      render();

      expect(el.querySelector('.banner--success')!.textContent).toContain('Cotización confirmada');
      expect(el.querySelector('tbody')!.textContent).toContain('Confirmado');
    });

    it('muestra el rechazo del backend', () => {
      setup('SUPPLIER');
      expectList(1, 20).flush(page([item(7, 'QUOTED')]));
      render();

      button('Confirmar').click();
      http
        .expectOne('/confirm_quote')
        .flush(
          { code: 'InsufficientQuota', message: 'Cupo insuficiente' },
          { status: 422, statusText: 'Unprocessable Entity' },
        );
      expectList(1, 20).flush(page([item(7, 'QUOTED')]));
      render();

      expect(el.querySelector('[role="alert"]')!.textContent).toContain('Cupo insuficiente');
    });
  });

  describe('reintentar y cerrar un desembolso fallido (RF-09)', () => {
    afterEach(() => vi.restoreAllMocks());

    it('solo un operador ve las acciones, y solo en DISBURSEMENT_FAILED', () => {
      setup('SUPPLIER');
      expectList(1, 20).flush(page([item(7, 'DISBURSEMENT_FAILED')]));
      render();
      expect(button('Reintentar')).toBeUndefined();
      expect(button('Cerrar')).toBeUndefined();

      fixture.destroy();
      TestBed.resetTestingModule();
      setup('OPERATOR');
      expectList(1, 20).flush(page([item(7, 'DISBURSEMENT_FAILED'), item(8, 'DISBURSING')]));
      render();
      const rows = el.querySelectorAll('tbody tr');
      const labels = (row: Element) =>
        Array.from(row.querySelectorAll('button')).map((b) => b.textContent!.trim());
      expect(labels(rows[0])).toEqual(['Reintentar', 'Cerrar']);
      expect(labels(rows[1])).toEqual([]);
    });

    it('reintenta con Idempotency-Key, deshabilita las acciones y refresca la lista', () => {
      setup('OPERATOR');
      expectList(1, 20).flush(page([item(7, 'DISBURSEMENT_FAILED')]));
      render();

      button('Reintentar').click();
      render();
      expect(button('Reintentando…').disabled).toBe(true);
      expect(button('Cerrar').disabled).toBe(true);

      const req = http.expectOne('/negotiations/7/retry');
      expect(req.request.method).toBe('POST');
      expect(req.request.headers.get('Idempotency-Key')).toBeTruthy();
      req.flush(
        { negotiationId: 7, status: 'DISBURSING' },
        { status: 202, statusText: 'Accepted' },
      );
      expectList(1, 20).flush(page([item(7, 'DISBURSING')]));
      render();

      expect(el.querySelector('.banner--success')!.textContent).toContain('Desembolso reintentado');
      expect(el.querySelector('tbody')!.textContent).toContain('En desembolso');
      expect(button('Reintentar')).toBeUndefined();
    });

    it('pide confirmacion antes de cerrar y no envia nada si se cancela', () => {
      setup('OPERATOR');
      expectList(1, 20).flush(page([item(7, 'DISBURSEMENT_FAILED')]));
      render();
      const ask = vi.spyOn(window, 'confirm').mockReturnValue(false);

      button('Cerrar').click();

      expect(ask).toHaveBeenCalledOnce();
      http.expectNone('/negotiations/7/close');
    });

    it('cierra tras confirmar y muestra el resultado', () => {
      setup('OPERATOR');
      expectList(1, 20).flush(page([item(7, 'DISBURSEMENT_FAILED')]));
      render();
      vi.spyOn(window, 'confirm').mockReturnValue(true);

      button('Cerrar').click();
      http
        .expectOne('/negotiations/7/close')
        .flush({ negotiationId: 7, status: 'CLOSED', releasedAmount: 2500.5 });
      expectList(1, 20).flush(page([item(7, 'CLOSED')]));
      render();

      expect(el.querySelector('.banner--success')!.textContent).toContain('Negociación cerrada');
      expect(el.querySelector('tbody')!.textContent).toContain('Cerrado');
    });

    it('ante una falla de red repite la accion con la misma clave', () => {
      setup('OPERATOR');
      expectList(1, 20).flush(page([item(7, 'DISBURSEMENT_FAILED')]));
      render();

      button('Reintentar').click();
      const first = http.expectOne('/negotiations/7/retry');
      const key = first.request.headers.get('Idempotency-Key');
      first.error(new ProgressEvent('error'));
      expectList(1, 20).flush(page([item(7, 'DISBURSEMENT_FAILED')]));
      render();
      expect(el.querySelector('[role="alert"]')!.textContent).toContain('no se duplicará');

      button('Reintentar').click();
      const second = http.expectOne('/negotiations/7/retry');
      expect(second.request.headers.get('Idempotency-Key')).toBe(key);
      second.flush({ negotiationId: 7, status: 'DISBURSING' }, { status: 202, statusText: 'Accepted' });
      expectList(1, 20).flush(page([item(7, 'DISBURSING')]));
    });

    it('muestra el rechazo del backend', () => {
      setup('OPERATOR');
      expectList(1, 20).flush(page([item(7, 'DISBURSEMENT_FAILED')]));
      render();

      button('Reintentar').click();
      http
        .expectOne('/negotiations/7/retry')
        .flush(
          { code: 'InvalidTransition', message: 'La negociacion esta en CLOSED y no se puede reintentar' },
          { status: 409, statusText: 'Conflict' },
        );
      expectList(1, 20).flush(page([item(7, 'CLOSED')]));
      render();

      expect(el.querySelector('[role="alert"]')!.textContent).toContain('no se puede reintentar');
    });
  });
});
