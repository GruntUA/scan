/**
 * Стани діалогу «Зі сканера»: налаштування → дозвіл браузера → агент → версія →
 * спарювання → сканування. Агент — підмінений fetch на 127.0.0.1.
 */
import { flushPromises, mount } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import ScannerDialog from './ScannerDialog.vue'

const request = vi.hoisted(() => vi.fn())
vi.mock('@/core/api/client', () => ({ default: { request } }))

const SETTINGS = {
  agent_port: 47115,
  installer_url: 'https://example.test/setup.exe',
  min_agent_version: '0.2.0',
  default_dpi: 200,
  default_color: 'Сірий',
}

type Reply = { status?: number; body?: unknown } | Error
let routes: Record<string, Reply>
let permission: PermissionState | 'unsupported'

function json(reply: Exclude<Reply, Error>) {
  const status = reply.status ?? 200
  return new Response(status === 204 ? null : JSON.stringify(reply.body ?? {}), { status })
}

beforeEach(() => {
  request.mockResolvedValue({ data: { data: SETTINGS } })
  routes = {}
  permission = 'granted'
  vi.stubGlobal(
    'fetch',
    vi.fn(async (url: string, init?: RequestInit) => {
      const key = `${init?.method ?? 'GET'} ${new URL(url).pathname}`
      const reply = routes[key]
      if (!reply || reply instanceof Error) throw reply ?? new TypeError('Failed to fetch')
      return json(reply)
    }),
  )
  vi.stubGlobal('navigator', {
    ...navigator,
    permissions: {
      query: async () => {
        if (permission === 'unsupported') throw new TypeError('unknown permission')
        return { state: permission }
      },
    },
  })
})

afterEach(() => {
  vi.unstubAllGlobals()
  localStorage.clear()
})

async function open() {
  const wrapper = mount(ScannerDialog, {
    props: { imageOnly: false, multiple: true },
    global: { stubs: { ScanPanel: { template: '<div data-test="scan-panel" />' } } },
  })
  await flushPromises()
  return wrapper
}

function button(wrapper: Awaited<ReturnType<typeof open>>, text: string) {
  const found = wrapper.findAll('button').find((b) => b.text().includes(text))
  if (!found) throw new Error(`no button «${text}» in: ${wrapper.text()}`)
  return found
}

describe('ScannerDialog', () => {
  it('shows why the settings did not load', async () => {
    request.mockRejectedValue(new Error('403 Forbidden'))
    const wrapper = await open()
    expect(wrapper.text()).toContain('Не вдалося завантажити налаштування сканування')
    expect(wrapper.text()).toContain('403 Forbidden')
  })

  it('asks for the browser permission only from a button', async () => {
    permission = 'prompt'
    routes['GET /status'] = { body: { version: '0.2.0', paired: true } }
    const wrapper = await open()
    expect(wrapper.text()).toContain('Підключення до сканера')
    expect(fetch).not.toHaveBeenCalled()

    await button(wrapper, 'Підключитися').trigger('click')
    await flushPromises()
    expect(wrapper.find('[data-test="scan-panel"]').exists()).toBe(true)
  })

  it('tells a denied permission apart from a missing agent', async () => {
    permission = 'denied'
    const wrapper = await open()
    expect(wrapper.text()).toContain('Браузер заборонив доступ до агента')
  })

  it('offers the installer when there is no agent', async () => {
    permission = 'unsupported'
    const wrapper = await open()
    expect(wrapper.text()).toContain('Агент сканування не знайдено')
    expect(wrapper.find('a').attributes('href')).toBe(SETTINGS.installer_url)

    // Agent started - «check again» finds it.
    routes['GET /status'] = { body: { version: '0.2.0', paired: false } }
    await button(wrapper, 'Перевірити ще раз').trigger('click')
    await flushPromises()
    expect(wrapper.text()).toContain('Спарювання з агентом')
  })

  it('asks to update an agent older than the minimum', async () => {
    routes['GET /status'] = { body: { version: '0.1.9', paired: true } }
    const wrapper = await open()
    expect(wrapper.text()).toContain('Оновіть агент сканування')
    expect(wrapper.text()).toContain('Встановлено версію 0.1.9, потрібна щонайменше 0.2.0')
  })

  it('pairs with the code from the agent window', async () => {
    routes['GET /status'] = { body: { version: '0.2.0', paired: false } }
    routes['POST /pair'] = { body: { pairing_id: 'p1' } }
    routes['POST /pair/confirm'] = { body: { token: 'secret' } }
    const wrapper = await open()

    await button(wrapper, 'Почати спарювання').trigger('click')
    await flushPromises()
    expect(wrapper.text()).toContain('Введіть 6 цифр')

    routes['GET /status'] = { body: { version: '0.2.0', paired: true } }
    await wrapper.find('input').setValue('123456')
    await flushPromises()

    const confirm = vi.mocked(fetch).mock.calls.find(([url]) => String(url).endsWith('/pair/confirm'))
    expect(JSON.parse(String(confirm?.[1]?.body))).toEqual({ pairing_id: 'p1', code: '123456' })
    expect(localStorage.getItem('scan.agentToken')).toBe('secret')
    expect(wrapper.find('[data-test="scan-panel"]').exists()).toBe(true)
  })

  it('asks for the code again when it does not match', async () => {
    routes['GET /status'] = { body: { version: '0.2.0', paired: false } }
    routes['POST /pair'] = { body: { pairing_id: 'p1' } }
    routes['POST /pair/confirm'] = { status: 403, body: 'bad code' }
    const wrapper = await open()

    await button(wrapper, 'Почати спарювання').trigger('click')
    await flushPromises()
    await wrapper.find('input').setValue('000000')
    await flushPromises()

    expect(wrapper.text()).toContain('Код не підійшов')
    expect(localStorage.getItem('scan.agentToken')).toBeNull()
  })

  it('cancels', async () => {
    permission = 'denied'
    const wrapper = await open()
    await button(wrapper, 'Скасувати').trigger('click')
    expect(wrapper.emitted('cancel')).toHaveLength(1)
  })
})
