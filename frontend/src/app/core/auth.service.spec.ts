import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { AuthService } from './auth.service';

function fakeToken(claims: object): string {
  const b64 = (o: object) => btoa(JSON.stringify(o)).replace(/=+$/, '');
  return `${b64({ alg: 'HS256' })}.${b64(claims)}.firma`;
}

describe('AuthService', () => {
  beforeEach(() => {
    localStorage.clear();
    TestBed.configureTestingModule({
      providers: [
        provideRouter([{ path: 'ingreso', children: [] }]),
        provideHttpClient(),
        provideHttpClientTesting(),
      ],
    });
  });

  it('guarda el token y expone el usuario tras /signin', () => {
    const auth = TestBed.inject(AuthService);
    const http = TestBed.inject(HttpTestingController);
    const token = fakeToken({ sub: 'proveedor1@demo.test', name: 'Proveedor', role: 'SUPPLIER' });

    auth.signIn('proveedor1@demo.test').subscribe();
    const req = http.expectOne('/signin');
    expect(req.request.body).toEqual({ username: 'proveedor1@demo.test' });
    req.flush({ token });

    expect(localStorage.getItem('prontopago.token')).toBe(token);
    expect(auth.user()).toEqual({
      username: 'proveedor1@demo.test',
      name: 'Proveedor',
      role: 'SUPPLIER',
    });
    expect(auth.isAuthenticated()).toBe(true);
  });

  it('un token vencido no cuenta como sesion y se borra', () => {
    const exp = Math.floor(Date.now() / 1000) - 60;
    localStorage.setItem('prontopago.token', fakeToken({ sub: 'x', role: 'OPERATOR', exp }));
    const auth = TestBed.inject(AuthService);

    expect(auth.isAuthenticated()).toBe(false);
    expect(localStorage.getItem('prontopago.token')).toBeNull();
  });

  it('signOut borra el token', () => {
    localStorage.setItem('prontopago.token', fakeToken({ sub: 'x', role: 'OPERATOR' }));
    const auth = TestBed.inject(AuthService);
    auth.signOut();
    expect(localStorage.getItem('prontopago.token')).toBeNull();
    expect(auth.user()).toBeNull();
  });
});
