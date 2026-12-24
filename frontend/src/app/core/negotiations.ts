import { NegotiationEventDetail, NegotiationEventType, NegotiationStatus } from './api';

/**
 * RF-F5: el enunciado no fija el mecanismo para actualizar el estado sin recargar.
 * Supuesto: se consulta el backend cada 3 segundos.
 */
export const POLL_INTERVAL_MS = 3000;

/** RN-13: todos los estados, en el orden del ciclo de vida. Son las opciones del filtro de la lista (RF-08). */
export const ALL_STATUSES: readonly NegotiationStatus[] = [
  'QUOTED',
  'CONFIRMED',
  'DISBURSING',
  'DISBURSED',
  'DISBURSEMENT_FAILED',
  'CANCELLED',
  'CLOSED',
  'EXPIRED',
];

export function isNegotiationStatus(value: string): value is NegotiationStatus {
  return (ALL_STATUSES as readonly string[]).includes(value);
}

/** Estados finales (RN-13: no tienen transiciones de salida). Una negociacion en uno de ellos ya no se consulta. */
export const FINAL_STATUSES: readonly NegotiationStatus[] = [
  'DISBURSED',
  'CANCELLED',
  'CLOSED',
  'EXPIRED',
];

export function isFinalStatus(status: NegotiationStatus): boolean {
  return FINAL_STATUSES.includes(status);
}

const STATUS_LABELS: Record<NegotiationStatus, string> = {
  QUOTED: 'Cotizado',
  CONFIRMED: 'Confirmado',
  DISBURSING: 'En desembolso',
  DISBURSED: 'Desembolsado',
  DISBURSEMENT_FAILED: 'Desembolso fallido',
  CANCELLED: 'Cancelado',
  CLOSED: 'Cerrado',
  EXPIRED: 'Vencido',
};

export function statusLabel(status: NegotiationStatus): string {
  return STATUS_LABELS[status] ?? status;
}

/** Clase del badge: error para el desembolso fallido, apagado para los estados finales. */
export function statusBadgeClass(status: NegotiationStatus): string {
  if (status === 'DISBURSEMENT_FAILED') return 'badge badge--error';
  if (status === 'DISBURSED') return 'badge badge--success';
  return isFinalStatus(status) ? 'badge badge--neutral' : 'badge';
}

const ACTOR_LABELS: Record<string, string> = {
  SUPPLIER: 'Proveedor',
  SYSTEM: 'Sistema',
  OPERATOR: 'Operador',
};

export function actorLabel(actor: string): string {
  return ACTOR_LABELS[actor] ?? actor;
}

const EVENT_TITLES: Record<NegotiationEventType, string> = {
  STATUS_CHANGED: 'Cambio de estado',
  PAYMENT_ATTEMPTED: 'Intento de pago',
  PAYMENT_TRANSIENT_ERROR: 'Error transitorio en el pago',
  PAYMENT_RESULT_UNKNOWN: 'Resultado del pago desconocido',
  PAYMENT_STATUS_CHECKED: 'Consulta del estado del pago',
};

const EVENT_DESCRIPTIONS: Record<NegotiationEventType, string> = {
  STATUS_CHANGED: '',
  PAYMENT_ATTEMPTED: 'Se envió el pago a tesorería.',
  PAYMENT_TRANSIENT_ERROR: 'Tesorería respondió con un error temporal; el pago se reintentará.',
  PAYMENT_RESULT_UNKNOWN: 'Tesorería no respondió; el resultado del pago es desconocido.',
  PAYMENT_STATUS_CHECKED: 'Se consultó en tesorería el estado del pago.',
};

export function eventTitle(event: NegotiationEventDetail): string {
  if (event.eventType === 'STATUS_CHANGED' && event.fromStatus === null)
    return 'Negociación creada';
  return EVENT_TITLES[event.eventType] ?? event.eventType;
}

export function eventDescription(event: NegotiationEventDetail): string {
  if (event.fromStatus === null) return `Se creó en estado ${statusLabel(event.toStatus)}.`;
  if (event.fromStatus !== event.toStatus) {
    return `Se cambió de ${statusLabel(event.fromStatus)} a ${statusLabel(event.toStatus)}.`;
  }
  return EVENT_DESCRIPTIONS[event.eventType] || `Estado: ${statusLabel(event.toStatus)}.`;
}

/** Fecha y hora tal como las entrega el backend (hora del negocio), sin convertir a la zona del navegador. */
export function businessDateTime(iso: string): string {
  return iso ? `${iso.substring(0, 10)} ${iso.substring(11, 16)}` : '';
}
