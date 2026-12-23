import { Routes } from '@angular/router';
import { authGuard, guestGuard, roleGuard } from './core/auth.guards';

export const routes: Routes = [
  {
    path: 'ingreso',
    title: 'Ingreso | ProntoPago',
    canActivate: [guestGuard],
    loadComponent: () => import('./pages/login').then((m) => m.Login),
  },
  {
    path: '',
    canActivate: [authGuard],
    loadComponent: () => import('./layout/layout').then((m) => m.Layout),
    children: [
      {
        path: '',
        pathMatch: 'full',
        title: 'Inicio | ProntoPago',
        loadComponent: () => import('./pages/home').then((m) => m.Home),
      },
      {
        path: 'facturas',
        title: 'Facturas | ProntoPago',
        canActivate: [roleGuard('SUPPLIER')],
        loadComponent: () => import('./pages/invoices').then((m) => m.Invoices),
      },
    ],
  },
  { path: '**', redirectTo: '' },
];
