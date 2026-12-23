import { TestBed } from '@angular/core/testing';
import { App } from './app';

describe('App', () => {
  it('should render Hola mundo', () => {
    const fixture = TestBed.createComponent(App);
    fixture.detectChanges();
    const compiled = fixture.nativeElement as HTMLElement;
    expect(compiled.querySelector('h1')?.textContent).toContain('Hola mundo');
  });
});
