import { Component, inject } from '@angular/core';
import { AuthService } from '../core/auth.service';

@Component({
  selector: 'app-home',
  template: `
    <h1>Bienvenido, {{ user()?.name }}</h1>
    <p class="lead">Use el menu lateral para acceder a las opciones disponibles para su usuario.</p>
  `,
})
export class Home {
  protected readonly user = inject(AuthService).user;
}
