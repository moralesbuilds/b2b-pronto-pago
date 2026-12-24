import { HttpClient } from '@angular/common/http';
import { Injectable, inject, signal } from '@angular/core';
import { Subscription } from 'rxjs';
import { AvailableQuota, backendMessage } from './api';

/**
 * RF-07 / RF-F6: cupo del pagador para la barra del layout y de los modales. Una sola copia compartida: todas las
 * barras muestran el mismo valor. No calcula dinero: guarda lo que responde GET /available_quota.
 */
@Injectable({ providedIn: 'root' })
export class QuotaService {
  private readonly http = inject(HttpClient);
  private request?: Subscription;

  private readonly state = signal<AvailableQuota | null>(null);
  private readonly loadingState = signal(false);
  private readonly errorState = signal<string | null>(null);

  /** Ultimo cupo recibido; se conserva si una consulta posterior falla. */
  readonly quota = this.state.asReadonly();
  readonly loading = this.loadingState.asReadonly();
  /** Mensaje de la ultima consulta fallida; null si la ultima respondio bien. */
  readonly error = this.errorState.asReadonly();

  /** Carga desde cero (al entrar al layout): descarta el cupo de una sesion anterior. */
  load(): void {
    this.state.set(null);
    this.refresh();
  }

  /** Vuelve a consultar el cupo. Una consulta en curso se reemplaza por la nueva. */
  refresh(): void {
    this.request?.unsubscribe();
    this.loadingState.set(true);
    this.request = this.http.get<AvailableQuota>('/available_quota').subscribe({
      next: (quota) => {
        this.state.set(quota);
        this.errorState.set(null);
        this.loadingState.set(false);
      },
      error: (err: unknown) => {
        this.errorState.set(backendMessage(err));
        this.loadingState.set(false);
      },
    });
  }

  /** Refresca solo si alguna barra ya cargo el cupo (p. ej. despues de confirmar una cotizacion). */
  refreshIfLoaded(): void {
    if (this.state() !== null || this.errorState() !== null) this.refresh();
  }
}
