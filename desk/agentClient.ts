/**
 * HTTP-клієнт локального агента сканування (127.0.0.1:<порт>) — див. PLAN.md, «Агент».
 *
 * Агент відповідає лише спареним origin: після спарювання токен лежить у
 * localStorage цього сайту і йде в `Authorization` (не-simple запит → preflight,
 * чужий origin агент відсікає ще на ньому).
 */
import client from '@/core/api/client'

export interface ClientSettings {
  agent_port: number
  installer_url: string
  min_agent_version: string
  default_dpi: number
  default_color: string
}

export interface AgentStatus {
  version: string
  /** Токен цього браузера дійсний для цього origin. */
  paired: boolean
}

export interface AgentDevice {
  driver: string
  id: string
  name: string
}

export interface DeviceCaps {
  sources: ScanSource[]
  dpi: number[]
  colors: ScanColor[]
}

export type ScanSource = 'auto' | 'flatbed' | 'feeder' | 'duplex'
export type ScanColor = 'color' | 'gray' | 'bw'

export interface ScanParams {
  driver: string
  device_id: string
  source: ScanSource
  dpi: number
  color: ScanColor
  /** Рідне вікно драйвера (WIA/TWAIN) замість цих параметрів. */
  native_ui: boolean
}

export interface ScanJob {
  id: string
  state: 'scanning' | 'ready' | 'failed' | 'cancelled'
  pages: number
  error: string | null
}

/** Колір із «Налаштувань сканування» (Select українською) → слово API агента. */
export function colorFromSetting(value: string): ScanColor {
  if (value === 'Кольоровий') return 'color'
  if (value === 'Чорно-білий') return 'bw'
  return 'gray'
}

/** Дозвіл Chrome 142+ Local Network Access на 127.0.0.1. `unsupported` — браузер про нього не знає. */
export type LoopbackPermission = 'granted' | 'prompt' | 'denied' | 'unsupported'

const TOKEN_KEY = 'scan.agentToken'
const STATUS_TIMEOUT_MS = 2000

export async function clientSettings(): Promise<ClientSettings> {
  const { data } = await client.post('/api/v1/method/scan.api.client_settings', {})
  return data.data as ClientSettings
}

export async function loopbackPermission(): Promise<LoopbackPermission> {
  try {
    const status = await navigator.permissions.query({ name: 'loopback-network' as PermissionName })
    return status.state
  } catch {
    return 'unsupported'
  }
}

export function agentToken(): string | null {
  return localStorage.getItem(TOKEN_KEY)
}

export function forgetToken(): void {
  localStorage.removeItem(TOKEN_KEY)
}

/** Чи `version` не старіша за `min` (числові частини x.y.z; порожня `min` — будь-яка). */
export function versionAtLeast(version: string, min: string): boolean {
  if (!min.trim()) return true
  const parts = (v: string) => v.trim().split(/[.+-]/).slice(0, 3).map((p) => Number.parseInt(p, 10) || 0)
  const a = parts(version)
  const b = parts(min)
  for (let i = 0; i < 3; i++) {
    const d = (a[i] ?? 0) - (b[i] ?? 0)
    if (d !== 0) return d > 0
  }
  return true
}

export class AgentError extends Error {
  constructor(
    message: string,
    readonly status: number,
  ) {
    super(message)
  }
}

export class Agent {
  constructor(readonly port: number) {}

  private url(path: string): string {
    return `http://127.0.0.1:${this.port}${path}`
  }

  private async send(path: string, init: RequestInit = {}, auth = true): Promise<Response> {
    const headers = new Headers(init.headers)
    const token = auth ? agentToken() : null
    if (token) headers.set('Authorization', `Bearer ${token}`)
    if (init.body) headers.set('Content-Type', 'application/json')
    const res = await fetch(this.url(path), { ...init, headers })
    if (!res.ok) {
      const text = await res.text().catch(() => '')
      throw new AgentError(text || res.statusText, res.status)
    }
    return res
  }

  private async request<T>(path: string, init: RequestInit = {}, auth = true): Promise<T> {
    const res = await this.send(path, init, auth)
    return (res.status === 204 ? undefined : await res.json()) as T
  }

  private async blob(path: string): Promise<Blob> {
    return (await this.send(path)).blob()
  }

  /** Стан агента або `null`, якщо його немає (не запущено, не встановлено, заблоковано). */
  async status(): Promise<AgentStatus | null> {
    try {
      return await this.request<AgentStatus>('/status', { signal: AbortSignal.timeout(STATUS_TIMEOUT_MS) })
    } catch {
      return null
    }
  }

  /** Починає спарювання: агент показує код у своєму вікні. */
  async startPairing(): Promise<string> {
    const { pairing_id } = await this.request<{ pairing_id: string }>('/pair', { method: 'POST' }, false)
    return pairing_id
  }

  /** Код, який користувач побачив у вікні агента, → токен цього origin. */
  async confirmPairing(pairingId: string, code: string): Promise<void> {
    const { token } = await this.request<{ token: string }>(
      '/pair/confirm',
      { method: 'POST', body: JSON.stringify({ pairing_id: pairingId, code }) },
      false,
    )
    localStorage.setItem(TOKEN_KEY, token)
  }

  async unpair(): Promise<void> {
    try {
      await this.request<void>('/pair', { method: 'DELETE' })
    } finally {
      forgetToken()
    }
  }

  /** Сканери на цьому комп’ютері (пошук мережевих триває до ~6 с). */
  /** `timeoutSec` — як довго кожен драйвер шукає (мережеві eSCL-сканери відповідають повільно); без нього — 6 с агента. */
  devices(timeoutSec?: number): Promise<AgentDevice[]> {
    return this.request<AgentDevice[]>(timeoutSec ? `/devices?timeout=${timeoutSec}` : '/devices')
  }

  caps(device: AgentDevice): Promise<DeviceCaps> {
    const q = new URLSearchParams({ driver: device.driver, id: device.id })
    return this.request<DeviceCaps>(`/devices/caps?${q}`)
  }

  /** Нова задача; сканування йде у фоні — стан через `job()`. */
  async startScan(params: ScanParams): Promise<string> {
    const { id } = await this.request<{ id: string }>('/scans', { method: 'POST', body: JSON.stringify(params) })
    return id
  }

  /** Ще прохід у ту саму задачу («Ще сторінку»). */
  async continueScan(jobId: string, params: ScanParams): Promise<void> {
    await this.request(`/scans/${jobId}/pages`, { method: 'POST', body: JSON.stringify(params) })
  }

  job(jobId: string): Promise<ScanJob> {
    return this.request<ScanJob>(`/scans/${jobId}`)
  }

  /** Мініатюра сторінки `n` (з 1). */
  thumb(jobId: string, n: number, size = 320): Promise<Blob> {
    return this.blob(`/scans/${jobId}/pages/${n}/thumb?size=${size}`)
  }

  async deletePage(jobId: string, n: number): Promise<void> {
    await this.request(`/scans/${jobId}/pages/${n}`, { method: 'DELETE' })
  }

  pdf(jobId: string): Promise<Blob> {
    return this.blob(`/scans/${jobId}/result?format=pdf`)
  }

  jpeg(jobId: string, n: number): Promise<Blob> {
    return this.blob(`/scans/${jobId}/result?format=jpeg&page=${n}`)
  }

  async deleteJob(jobId: string): Promise<void> {
    await this.request(`/scans/${jobId}`, { method: 'DELETE' })
  }
}
