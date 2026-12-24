import { UserRole } from './auth.service';

export interface MenuItem {
  label: string;
  path: string;
  roles: UserRole[];
}

/** Opciones del menu lateral, en orden. Cada una indica los roles que pueden verla. */
export const MENU: MenuItem[] = [
  { label: 'Inicio', path: '/', roles: ['SUPPLIER', 'OPERATOR'] },
  { label: 'Facturas', path: '/facturas', roles: ['SUPPLIER'] },
  { label: 'Negociaciones', path: '/negociaciones', roles: ['SUPPLIER', 'OPERATOR'] },
];
