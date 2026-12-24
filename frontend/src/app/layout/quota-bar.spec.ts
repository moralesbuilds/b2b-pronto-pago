import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { QuotaService } from '../core/quota.service';
import { QuotaBar } from './quota-bar';

describe('QuotaBar (RF-F6)', () => {
  let fixture: ComponentFixture<QuotaBar>;
  let http: HttpTestingController;
  let el: HTMLElement;

  beforeEach(() => {
    TestBed.configureTestingModule({
      imports: [QuotaBar],
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(QuotaBar);
    el = fixture.nativeElement;
  });

  afterEach(() => http.verify());

  it('muestra los montos del backend con formato USD, el disponible primero', async () => {
    TestBed.inject(QuotaService).load();
    http.expectOne('/available_quota').flush({
      payerId: 'P-001',
      limit: '50000.00',
      reserved: '2006.50',
      used: '0.00',
      available: '47993.50',
    });
    await fixture.whenStable();

    const fields = [...el.querySelectorAll('.quota-bar__fields .quota-bar__field')].map((f) =>
      [f.querySelector('dt')?.textContent?.trim(), f.querySelector('dd')?.textContent?.trim()].join(
        ' ',
      ),
    );
    expect(fields).toEqual([
      'Cupo disponible $47,993.50',
      'Límite $50,000.00',
      'Reservado $2,006.50',
      'Utilizado $0.00',
    ]);
    // El panel plegable tiene los campos secundarios y empieza cerrado.
    const panel = el.querySelector<HTMLElement>('.quota-bar__panel')!;
    expect(panel.hidden).toBe(true);
    expect(panel.querySelectorAll('.quota-bar__field').length).toBe(3);
  });

  it('abre y cierra el panel con el boton', async () => {
    TestBed.inject(QuotaService).load();
    http.expectOne('/available_quota').flush({
      payerId: 'P-001',
      limit: '1.00',
      reserved: '0.00',
      used: '0.00',
      available: '1.00',
    });
    await fixture.whenStable();

    const toggle = el.querySelector<HTMLButtonElement>('.quota-bar__toggle')!;
    expect(toggle.getAttribute('aria-expanded')).toBe('false');
    toggle.click();
    await fixture.whenStable();

    expect(toggle.getAttribute('aria-expanded')).toBe('true');
    expect(el.querySelector<HTMLElement>('.quota-bar__panel')!.hidden).toBe(false);
  });

  it('muestra el error del backend y permite reintentar', async () => {
    TestBed.inject(QuotaService).load();
    http
      .expectOne('/available_quota')
      .flush(
        { code: 'PayerNotFound', message: 'No hay un pagador registrado' },
        { status: 404, statusText: 'Not Found' },
      );
    await fixture.whenStable();

    expect(el.textContent).toContain('No hay un pagador registrado');
    el.querySelector<HTMLButtonElement>('.quota-bar__retry')!.click();
    http.expectOne('/available_quota').flush({
      payerId: 'P-001',
      limit: '1.00',
      reserved: '0.00',
      used: '0.00',
      available: '1.00',
    });
  });
});
