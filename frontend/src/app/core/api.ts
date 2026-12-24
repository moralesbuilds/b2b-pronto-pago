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

export type NegotiationStatus =
  | 'QUOTED'
  | 'CONFIRMED'
  | 'DISBURSING'
  | 'DISBURSED'
  | 'DISBURSEMENT_FAILED'
  | 'CANCELLED'
  | 'CLOSED'
  | 'EXPIRED';

/**
 * Una negociacion de GET /negotiations. `status` ya viene como lo debe ver el cliente: una cotizacion vencida
 * llega como EXPIRED (RN-10). Las horas vienen en hora del negocio.
 */
export interface NegotiationItem {
  id: number;
  /** Nombre del proveedor. */
  supplier: string;
  status: NegotiationStatus;
  valueDate: string;
  totalAmount: number;
  totalDiscount: number;
  totalCommission: number;
  /** RN-07: lo que se paga al proveedor. */
  totalNet: number;
  quotedAt: string;
  expiresAt: string;
}

export interface NegotiationListResponse {
  page: number;
  pageSize: number;
  totalItems: number;
  totalPages: number;
  items: NegotiationItem[];
}

/** Una factura de la negociacion con el calculo guardado al cotizar. `annualRate` es una fraccion. */
export interface NegotiationInvoiceDetail {
  invoice: string;
  amount: number;
  dueDate: string;
  termDays: number;
  annualRate: number;
  discount: number;
  commission: number;
  net: number;
}

export type NegotiationEventType =
  | 'STATUS_CHANGED'
  | 'PAYMENT_ATTEMPTED'
  | 'PAYMENT_TRANSIENT_ERROR'
  | 'PAYMENT_RESULT_UNKNOWN'
  | 'PAYMENT_STATUS_CHECKED';

/** RN-20: un registro de la bitacora. `fromStatus` es nulo en la creacion de la negociacion. */
export interface NegotiationEventDetail {
  id: number;
  eventType: NegotiationEventType;
  fromStatus: NegotiationStatus | null;
  toStatus: NegotiationStatus;
  actor: string;
  occurredAt: string;
  correlationId: string;
}

/** Accion que el usuario puede pedir sobre una negociacion (RN-13). */
export type NegotiationAction = 'CONFIRM' | 'CANCEL' | 'RETRY' | 'CLOSE';

/**
 * GET /negotiations/{id}. Los eventos vienen del mas reciente al mas antiguo. `allowedActions`: lo que el usuario
 * autenticado puede pedir ahora segun el estado y su rol; lo decide el backend (RN-19).
 */
export interface NegotiationDetail {
  id: number;
  status: NegotiationStatus;
  payer: string;
  valueDate: string;
  totalAmount: number;
  totalDiscount: number;
  totalCommission: number;
  totalNet: number;
  quotedAt: string;
  expiresAt: string;
  invoices: NegotiationInvoiceDetail[];
  events: NegotiationEventDetail[];
  allowedActions: NegotiationAction[];
}

/**
 * POST /confirm_quote. 202 con result "ok": la negociacion quedo CONFIRMED con el cupo y las facturas reservados.
 * 422 con result "failed": alguna factura ya no es valida (motivos en `errors`) y no se reservo nada.
 */
export interface ConfirmQuoteResponse {
  result: 'ok' | 'failed';
  negotiationId: number;
  invoices: QuotedInvoice[];
  status?: NegotiationStatus;
  payer?: string;
  valueDate?: string;
  totals?: QuoteTotals;
  /** RN-12: cupo reservado (suma del valor de las facturas, no del neto). */
  reservedAmount?: number;
  confirmedAt?: string;
}

/**
 * GET /available_quota (RF-07). Los montos llegan como texto en USD con 2 decimales y ya calculados por el backend
 * (RN-12: available = limit − reserved − used); el frontend solo les da formato.
 */
export interface AvailableQuota {
  payerId: string;
  limit: string;
  reserved: string;
  used: string;
  available: string;
}

/**
 * POST /negotiations/{id}/retry (202) y POST /negotiations/{id}/close (200), solo para operadores (RF-09), y
 * POST /negotiations/{id}/cancel (200), solo para proveedores (RF-06). `status` es el estado nuevo: DISBURSING al
 * reintentar, CLOSED al cerrar o CANCELLED al cancelar. `releasedAmount` al cerrar o cancelar: el cupo liberado
 * (RN-12: suma del valor de las facturas).
 */
export interface NegotiationActionResponse {
  negotiationId: number;
  status: NegotiationStatus;
  releasedAmount?: number;
}
