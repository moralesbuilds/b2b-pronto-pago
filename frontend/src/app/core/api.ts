import { HttpErrorResponse } from '@angular/common/http';

/** Respuesta de error del backend: { code, message }. */
export interface ErrorResponse {
  code: string;
  message: string;
}

export interface SignInResponse {
  token: string;
}

export interface IneligibilityReason {
  code: string;
  message: string;
}

export interface InvoiceItem {
  id: number;
  invoice: string;
  amount: number;
  dueDate: string;
  status: string;
  termDays: number;
  eligible: boolean;
  ineligibilityReasons: IneligibilityReason[];
}

export interface InvoiceListResponse {
  valueDate: string;
  items: InvoiceItem[];
}

/** Una factura del lote cotizado: trae su calculo si es valida o sus motivos en `errors` si no. */
export interface QuotedInvoice {
  invoice: string;
  amount?: number;
  dueDate?: string;
  termDays?: number;
  /** Fraccion: 0.09 = 9 %. */
  annualRate?: number;
  discount?: number;
  commission?: number;
  net?: number;
  errors?: IneligibilityReason[];
}

export interface QuoteTotals {
  amount: number;
  discount: number;
  commission: number;
  net: number;
}

/** 201 con result "ok" trae la negociacion; 422 con result "failed" solo el detalle por factura (RN-09). */
export interface QuoteInvoicesResponse {
  result: 'ok' | 'failed';
  invoices: QuotedInvoice[];
  negotiationId?: number;
  valueDate?: string;
  /** Hora del negocio en que se cotizo; con expiresAt da la vigencia sin usar el reloj del navegador. */
  quotedAt?: string;
  expiresAt?: string;
  totals?: QuoteTotals;
}

/**
 * Devuelve el mensaje que manda el backend. Si no hay uno (backend caido, red, etc.)
 * se usa un texto generico, porque no hay nada del backend que mostrar.
 */
export function backendMessage(error: unknown): string {
  if (error instanceof HttpErrorResponse) {
    const body = error.error as Partial<ErrorResponse> | null;
    if (body && typeof body.message === 'string' && body.message.trim()) return body.message;
    if (error.status === 0) return 'No fue posible conectarse con el servidor.';
  }
  return 'Ocurrio un error inesperado. Intente de nuevo.';
}
