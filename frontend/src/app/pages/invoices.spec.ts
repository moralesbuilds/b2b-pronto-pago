import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { InvoiceItem, QuoteInvoicesResponse } from '../core/api';
import { Invoices } from './invoices';

function invoice(id: number, code: string, eligible = true): InvoiceItem {
  return {
    id,
    invoice: code,
    amount: 1000,
    dueDate: '2026-04-01',
    status: 'AVAILABLE',
    termDays: 30,
    eligible,
    ineligibilityReasons: eligible ? [] : [{ code: 'TERM_TOO_SHORT', message: 'Plazo corto.' }],
  };
}

const OK: QuoteInvoicesResponse = {
  result: 'ok',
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
  negotiationId: 7,
  valueDate: '2026-03-02',
  quotedAt: '2026-03-02T10:00:00-05:00',
  expiresAt: '2026-03-02T10:15:00-05:00',
  totals: { amount: 2500.5, discount: 18.75, commission: 12.5, net: 2469.25 },
};

describe('Invoices: cotizar (RF-F3)', () => {
  let fixture: ComponentFixture<Invoices>;
  let http: HttpTestingController;
  let el: HTMLElement;

  const quoteButton = () =>
    Array.from(el.querySelectorAll<HTMLButtonElement>('.table-toolbar button')).find(
      (b) => b.textContent?.trim() === 'Cotizar',
    )!;
  const dialog = () => el.querySelector('dialog');
  const dialogButton = (text: string) =>
    Array.from(dialog()!.querySelectorAll<HTMLButtonElement>('button')).find(
      (b) => b.textContent?.trim() === text,
    )!;

  async function render(): Promise<void> {
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
  }

  beforeEach(async () => {
    // jsdom no implementa showModal/close del <dialog>.
    HTMLDialogElement.prototype.showModal ??= function (this: HTMLDialogElement) {
      this.setAttribute('open', '');
    };
    HTMLDialogElement.prototype.close ??= function (this: HTMLDialogElement) {
      this.removeAttribute('open');
      this.dispatchEvent(new Event('close'));
    };

    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(Invoices);
    el = fixture.nativeElement;
    fixture.detectChanges();
    http.expectOne('/invoices').flush({
      valueDate: '2026-03-02',
      items: [invoice(1, 'INV-001'), invoice(2, 'INV-002'), invoice(3, 'INV-009', false)],
    });
    await render();
  });

  afterEach(() => http.verify());

  async function selectAndOpen(...ids: number[]): Promise<void> {
    for (const id of ids) el.querySelector<HTMLInputElement>(`#inv-${id}`)!.click();
    await render();
    quoteButton().click();
    await render();
  }

  it('deshabilita el boton sin facturas seleccionadas', async () => {
    expect(quoteButton().disabled).toBe(true);
    el.querySelector<HTMLInputElement>('#inv-1')!.click();
    await render();
    expect(quoteButton().disabled).toBe(false);
  });

  it('muestra las facturas seleccionadas y cancela sin llamar al backend', async () => {
    await selectAndOpen(1, 2);

    expect(dialog()?.open).toBe(true);
    expect(dialog()!.textContent).toContain('INV-001');
    expect(dialog()!.textContent).toContain('INV-002');
    expect(dialog()!.textContent).not.toContain('INV-009');

    dialogButton('Cancelar').click();
    await render();
    expect(dialog()).toBeNull();
    http.expectNone('/quote_invoices');
  });

  it('cotiza, muestra el desglose del backend y recarga la tabla', async () => {
    await selectAndOpen(1);
    dialogButton('Cotizar').click();
    await render();

    const req = http.expectOne('/quote_invoices');
    expect(req.request.body).toEqual({ invoices: ['INV-001'] });
    expect(req.request.headers.get('Idempotency-Key')).toBeTruthy();
    expect(dialogButton('Cotizando…').disabled).toBe(true);

    req.flush(OK, { status: 201, statusText: 'Created' });
    await render();

    const text = dialog()!.textContent!;
    expect(text).toContain('$2,469.25');
    expect(text).toContain('$18.75');
    expect(text).toContain('9.00%');
    expect(text).toContain('2026-03-02');
    expect(text).toContain('15:00');
    expect(text).toContain('10:15');

    // La tabla se refresca sola tras una cotizacion exitosa.
    http
      .expectOne('/invoices')
      .flush({ valueDate: '2026-03-02', items: [invoice(1, 'INV-001', false)] });
    await render();
    expect(dialog()?.open).toBe(true);

    dialogButton('Cerrar').click();
    await render();
    expect(dialog()).toBeNull();
  });

  it('explica el motivo de cada factura cuando el lote falla y no recarga la tabla (RN-09)', async () => {
    await selectAndOpen(1, 2);
    dialogButton('Cotizar').click();
    await render();

    http.expectOne('/quote_invoices').flush(
      {
        result: 'failed',
        invoices: [
          { invoice: 'INV-001', amount: 1000, net: 987.5 },
          {
            invoice: 'INV-002',
            errors: [{ code: 'IN_ACTIVE_NEGOTIATION', message: 'Esta en negociacion.' }],
          },
        ],
      },
      { status: 422, statusText: 'Unprocessable Entity' },
    );
    await render();

    const text = dialog()!.textContent!;
    expect(text).toContain('No se cotizó ninguna factura');
    expect(text).toContain('Esta en negociacion.');
    expect(text).toContain('Rechazada');
    expect(text).toContain('Válida');
    http.expectNone('/invoices');
  });

  it('muestra otros errores en el modal y reintenta con una clave nueva', async () => {
    await selectAndOpen(1);
    dialogButton('Cotizar').click();
    await render();

    const first = http.expectOne('/quote_invoices');
    const firstKey = first.request.headers.get('Idempotency-Key');
    first.flush(
      { code: 'InvalidBatchSize', message: 'El lote debe tener de 1 a 50 facturas' },
      { status: 400, statusText: 'Bad Request' },
    );
    await render();

    expect(dialog()!.querySelector('[role="alert"]')!.textContent).toContain(
      'El lote debe tener de 1 a 50 facturas',
    );

    dialogButton('Reintentar').click();
    await render();
    const retry = http.expectOne('/quote_invoices');
    expect(retry.request.headers.get('Idempotency-Key')).not.toBe(firstKey);
    retry.flush(OK, { status: 201, statusText: 'Created' });
    http.expectOne('/invoices').flush({ valueDate: '2026-03-02', items: [] });
  });

  it('reusa la clave si el intento anterior no obtuvo respuesta (RN-18)', async () => {
    await selectAndOpen(1);
    dialogButton('Cotizar').click();
    await render();

    const first = http.expectOne('/quote_invoices');
    const firstKey = first.request.headers.get('Idempotency-Key');
    first.error(new ProgressEvent('error'), { status: 0 });
    await render();
    expect(dialog()!.textContent).toContain('No fue posible conectarse con el servidor.');

    dialogButton('Reintentar').click();
    await render();
    const retry = http.expectOne('/quote_invoices');
    expect(retry.request.headers.get('Idempotency-Key')).toBe(firstKey);
    retry.flush(
      { code: 'InvalidRequest', message: 'x' },
      { status: 400, statusText: 'Bad Request' },
    );
  });
});

describe('Invoices: razones de no elegibilidad', () => {
  let fixture: ComponentFixture<Invoices>;
  let http: HttpTestingController;
  let el: HTMLElement;

  async function render(): Promise<void> {
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
  }

  const reasonsButtons = () =>
    Array.from(el.querySelectorAll<HTMLButtonElement>('td.col-actions button'));

  beforeEach(async () => {
    HTMLDialogElement.prototype.showModal ??= function (this: HTMLDialogElement) {
      this.setAttribute('open', '');
    };
    HTMLDialogElement.prototype.close ??= function (this: HTMLDialogElement) {
      this.removeAttribute('open');
      this.dispatchEvent(new Event('close'));
    };

    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(Invoices);
    el = fixture.nativeElement;
    fixture.detectChanges();
    const twoReasons: InvoiceItem = {
      ...invoice(4, 'INV-010', false),
      ineligibilityReasons: [
        { code: 'TERM_TOO_SHORT', message: 'Plazo corto.' },
        { code: 'NOT_AVAILABLE', message: 'La factura no esta disponible.' },
      ],
    };
    http.expectOne('/invoices').flush({
      valueDate: '2026-03-02',
      items: [invoice(1, 'INV-001'), invoice(3, 'INV-009', false), twoReasons],
    });
    await render();
  });

  afterEach(() => http.verify());

  it('pone el boton solo en las facturas no elegibles, con tooltip asociado', () => {
    const buttons = reasonsButtons();
    expect(buttons).toHaveLength(2);
    expect(buttons[0].getAttribute('aria-label')).toContain('INV-009');

    const tip = el.querySelector(`#${buttons[0].getAttribute('aria-describedby')}`)!;
    expect(tip.getAttribute('role')).toBe('tooltip');
    expect(tip.textContent?.trim()).toBe('Tiene 1 razón por la que no es elegible');
    const tip2 = el.querySelector(`#${buttons[1].getAttribute('aria-describedby')}`)!;
    expect(tip2.textContent?.trim()).toBe('Tiene 2 razones por las que no es elegible');
  });

  it('muestra todas las razones en un dialogo y devuelve el foco al boton al cerrar', async () => {
    const trigger = reasonsButtons()[1];
    trigger.focus();
    trigger.click();
    await render();

    const dialog = el.querySelector('dialog')!;
    expect(dialog.open).toBe(true);
    expect(dialog.textContent).toContain('INV-010');
    const items = Array.from(dialog.querySelectorAll('li')).map((li) => li.textContent?.trim());
    expect(items).toEqual(['Plazo corto.', 'La factura no esta disponible.']);

    dialog.querySelector<HTMLButtonElement>('.dialog__footer button')!.click();
    await render();
    await Promise.resolve();
    expect(el.querySelector('dialog')).toBeNull();
    expect(document.activeElement).toBe(reasonsButtons()[1]);
  });

  it('oculta el tooltip con Esc', async () => {
    const button = reasonsButtons()[0];
    button.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
    await render();
    expect(button.parentElement!.classList).toContain('tooltip-host--dismissed');
  });
});
