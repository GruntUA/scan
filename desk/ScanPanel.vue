<script setup lang="ts">
/**
 * Сканування в діалозі «Зі сканера», коли агент підключено й спарено (ScannerDialog).
 *
 * Одна задача агента на весь діалог: «Сканувати» починає її, наступні проходи
 * («Ще сторінку») докладають сторінки туди ж. «Додати» забирає PDF (або JPEG-и
 * для поля-зображення) і видає `files`; задача прибирається при закритті.
 */
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { FileScan, RefreshCw, ScanLine, Trash2, Unplug } from '@lucide/vue'
import { Button } from '@/components/ui/button'
import { Empty, EmptyContent, EmptyDescription, EmptyHeader, EmptyMedia, EmptyTitle } from '@/components/ui/empty'
import { Field, FieldDescription, FieldGroup, FieldLabel } from '@/components/ui/field'
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select'
import { Spinner } from '@/components/ui/spinner'
import { Switch } from '@/components/ui/switch'
import {
  type Agent,
  type AgentDevice,
  AgentError,
  type ClientSettings,
  colorFromSetting,
  type DeviceCaps,
  type ScanColor,
  type ScanParams,
  type ScanSource,
} from './agentClient'

const props = defineProps<{
  agent: Agent
  settings: ClientSettings
  imageOnly: boolean
  multiple: boolean
}>()

const emit = defineEmits<{
  files: [File[]]
  cancel: []
  /** Агент більше не знає цей браузер (токен відкликано) — спарити знову. */
  reconnect: []
  unpair: []
}>()

const SOURCE_LABELS: Record<ScanSource, string> = {
  auto: 'Автоматично',
  flatbed: 'Скло (планшет)',
  feeder: 'Автоподавач',
  duplex: 'Автоподавач, дві сторони',
}
const COLOR_LABELS: Record<ScanColor, string> = { color: 'Кольоровий', gray: 'Сірий', bw: 'Чорно-білий' }
const STANDARD_DPI = [100, 150, 200, 300, 400, 600]
const NATIVE_UI_DRIVERS = ['wia', 'twain']
const POLL_MS = 600
const CHOICE_KEY = 'scan.lastChoice'

interface Choice {
  device?: string
  source?: ScanSource
  dpi?: number
  color?: ScanColor
  nativeUi?: boolean
}

function loadChoice(): Choice {
  try {
    return JSON.parse(localStorage.getItem(CHOICE_KEY) || '{}') as Choice
  } catch {
    return {}
  }
}

function saveChoice(choice: Choice) {
  try {
    localStorage.setItem(CHOICE_KEY, JSON.stringify(choice))
  } catch {
    // Приватне вікно — без запам’ятовування.
  }
}

const remembered = loadChoice()

const devices = ref<AgentDevice[] | null>(null)
const loadingDevices = ref(false)
const deviceKey = ref('')
const caps = ref<DeviceCaps | null>(null)
const source = ref<ScanSource>(remembered.source ?? 'auto')
const dpi = ref(String(remembered.dpi ?? props.settings.default_dpi))
const color = ref<ScanColor>(remembered.color ?? colorFromSetting(props.settings.default_color))
const nativeUi = ref(remembered.nativeUi ?? false)
const format = ref<'pdf' | 'jpeg'>(props.imageOnly ? 'jpeg' : 'pdf')

const jobId = ref<string | null>(null)
const scanning = ref(false)
const finishing = ref(false)
const thumbs = ref<string[]>([])
const error = ref('')
let disposed = false

const keyOf = (d: AgentDevice) => `${d.driver}|${d.id}`
const device = computed(() => devices.value?.find((d) => keyOf(d) === deviceKey.value) ?? null)
const supportsNativeUi = computed(() => !!device.value && NATIVE_UI_DRIVERS.includes(device.value.driver))
const useNativeUi = computed(() => supportsNativeUi.value && nativeUi.value)

const sourceOptions = computed<ScanSource[]>(() => caps.value?.sources ?? ['auto', 'flatbed', 'feeder', 'duplex'])
const colorOptions = computed<ScanColor[]>(() =>
  caps.value?.colors.length ? caps.value.colors : ['color', 'gray', 'bw'],
)
const dpiOptions = computed(() => {
  const supported = caps.value?.dpi ?? []
  const list = supported.length ? STANDARD_DPI.filter((d) => supported.includes(d)) : [...STANDARD_DPI]
  const current = Number(dpi.value)
  if (!list.includes(current)) list.push(current)
  return (list.length ? list : STANDARD_DPI).sort((a, b) => a - b)
})

/** JPEG-и в поле на один файл — лише перша сторінка. */
const onlyFirstPage = computed(() => format.value === 'jpeg' && !props.multiple)
const pageCount = computed(() => thumbs.value.length)
const canAdd = computed(() => pageCount.value > 0 && !scanning.value && !finishing.value)
const addLabel = computed(() => {
  if (format.value === 'pdf') return `Додати PDF (${pageCount.value} стор.)`
  const n = onlyFirstPage.value ? Math.min(1, pageCount.value) : pageCount.value
  return n === 1 ? 'Додати зображення' : `Додати ${n} зображ.`
})

function fail(e: unknown) {
  if (e instanceof AgentError && (e.status === 401 || e.status === 403)) {
    emit('reconnect')
    return
  }
  error.value =
    e instanceof AgentError ? e.message : 'Агент не відповідає — перевірте, що «Ґрунт Сканер» запущено.'
}

/** Перший пошук — швидкий; «Шукати ще раз» чекає довше: мережеві МФУ (eSCL) відповідають повільно. */
const THOROUGH_SEARCH_SEC = 15

async function loadDevices(thorough = false) {
  loadingDevices.value = true
  error.value = ''
  try {
    const list = await props.agent.devices(thorough ? THOROUGH_SEARCH_SEC : undefined)
    devices.value = list
    const keep = list.find((d) => keyOf(d) === (deviceKey.value || remembered.device))
    deviceKey.value = keep ? keyOf(keep) : list[0] ? keyOf(list[0]) : ''
  } catch (e) {
    fail(e)
  } finally {
    loadingDevices.value = false
  }
}

watch(deviceKey, async () => {
  caps.value = null
  const d = device.value
  if (!d) return
  try {
    const c = await props.agent.caps(d)
    if (device.value !== d) return
    caps.value = c
    if (!c.sources.includes(source.value)) source.value = 'auto'
    if (c.colors.length && !c.colors.includes(color.value)) color.value = c.colors[0]!
  } catch {
    // Без можливостей пристрою — повні списки; агент перевірить сам.
  }
})

const sleep = (ms: number) => new Promise((resolve) => setTimeout(resolve, ms))

/** Підтягує мініатюри сторінок, яких ще немає. */
async function syncThumbs(id: string, count: number) {
  for (let n = thumbs.value.length + 1; n <= count; n++) {
    const blob = await props.agent.thumb(id, n)
    if (disposed || jobId.value !== id) return
    thumbs.value.push(URL.createObjectURL(blob))
  }
}

async function scan() {
  const d = device.value
  if (!d || scanning.value) return
  const params: ScanParams = {
    driver: d.driver,
    device_id: d.id,
    source: source.value,
    dpi: Number(dpi.value),
    color: color.value,
    native_ui: useNativeUi.value,
  }
  saveChoice({ device: keyOf(d), source: source.value, dpi: params.dpi, color: color.value, nativeUi: nativeUi.value })
  error.value = ''
  scanning.value = true
  const before = thumbs.value.length
  try {
    let id = jobId.value
    if (id) await props.agent.continueScan(id, params)
    else id = jobId.value = await props.agent.startScan(params)
    for (;;) {
      const job = await props.agent.job(id)
      if (disposed) return
      await syncThumbs(id, job.pages)
      if (job.state !== 'scanning') {
        if (job.state === 'failed') error.value = job.error || 'Сканування не вдалося.'
        else if (job.state === 'ready' && job.pages === before)
          error.value = 'Сканер не повернув жодної сторінки — перевірте, чи покладено документ.'
        break
      }
      await sleep(POLL_MS)
    }
  } catch (e) {
    fail(e)
  } finally {
    scanning.value = false
  }
}

async function removePage(index: number) {
  const id = jobId.value
  if (!id || scanning.value) return
  try {
    await props.agent.deletePage(id, index + 1)
    const [url] = thumbs.value.splice(index, 1)
    if (url) URL.revokeObjectURL(url)
  } catch (e) {
    fail(e)
  }
}

function stamp(): string {
  const d = new Date()
  const p = (n: number) => String(n).padStart(2, '0')
  return `${d.getFullYear()}${p(d.getMonth() + 1)}${p(d.getDate())}-${p(d.getHours())}${p(d.getMinutes())}${p(d.getSeconds())}`
}

async function add() {
  const id = jobId.value
  if (!id || !canAdd.value) return
  finishing.value = true
  error.value = ''
  try {
    const name = `scan-${stamp()}`
    let files: File[]
    if (format.value === 'pdf') {
      files = [new File([await props.agent.pdf(id)], `${name}.pdf`, { type: 'application/pdf' })]
    } else {
      const count = onlyFirstPage.value ? 1 : pageCount.value
      files = []
      for (let n = 1; n <= count; n++) {
        const suffix = count > 1 ? `-${n}` : ''
        files.push(new File([await props.agent.jpeg(id, n)], `${name}${suffix}.jpg`, { type: 'image/jpeg' }))
      }
    }
    emit('files', files)
  } catch (e) {
    fail(e)
  } finally {
    finishing.value = false
  }
}

onMounted(() => loadDevices())

onBeforeUnmount(() => {
  disposed = true
  thumbs.value.forEach((url) => URL.revokeObjectURL(url))
  if (jobId.value) props.agent.deleteJob(jobId.value).catch(() => undefined)
})
</script>

<template>
  <div class="flex min-h-0 flex-1 flex-col">
    <div v-if="devices === null" class="flex flex-1 flex-col items-center justify-center gap-3 px-4">
      <template v-if="loadingDevices">
        <Spinner />
        <p class="text-sm text-muted-foreground">Пошук сканерів…</p>
      </template>
      <template v-else>
        <p class="text-sm text-destructive">{{ error }}</p>
        <Button variant="outline" @click="loadDevices()"><RefreshCw /> Спробувати ще раз</Button>
      </template>
    </div>

    <Empty v-else-if="devices.length === 0" class="flex-1">
      <EmptyHeader>
        <EmptyMedia variant="icon"><ScanLine /></EmptyMedia>
        <EmptyTitle>Сканерів не знайдено</EmptyTitle>
        <EmptyDescription>
          <span class="block">
            <b>USB-сканер</b> — увімкніть його й установіть драйвер від виробника (WIA або TWAIN).
          </span>
          <span class="mt-2 block">
            <b>Мережевий МФУ</b> — має бути в тій самій мережі й підтримувати eSCL (AirScan);
            інакше під’єднайте його по USB.
          </span>
          <span class="mt-2 block">
            Повторний пошук чекає мережеві сканери довше. Що бачить кожен драйвер — у меню
            значка «Ґрунт Сканер» біля годинника: «Перевірити сканери…».
          </span>
        </EmptyDescription>
      </EmptyHeader>
      <EmptyContent>
        <Button variant="outline" :disabled="loadingDevices" @click="loadDevices(true)">
          <Spinner v-if="loadingDevices" /><RefreshCw v-else /> Шукати ще раз
        </Button>
      </EmptyContent>
    </Empty>

    <div v-else class="flex min-h-0 flex-1 flex-col gap-4 px-4 md:flex-row">
      <aside class="flex shrink-0 flex-col gap-4 md:w-64 md:overflow-y-auto">
        <FieldGroup class="gap-4">
          <Field>
            <FieldLabel for="scan-device">Сканер</FieldLabel>
            <div class="flex gap-1">
              <Select v-model="deviceKey" :disabled="scanning">
                <SelectTrigger id="scan-device" class="w-full min-w-0">
                  <SelectValue placeholder="Оберіть сканер" />
                </SelectTrigger>
                <SelectContent>
                  <SelectItem v-for="d in devices" :key="keyOf(d)" :value="keyOf(d)">
                    {{ d.name }} <span class="text-muted-foreground">· {{ d.driver.toUpperCase() }}</span>
                  </SelectItem>
                </SelectContent>
              </Select>
              <Button variant="ghost" size="icon" aria-label="Шукати сканери ще раз" :disabled="scanning || loadingDevices"
                @click="loadDevices(true)">
                <Spinner v-if="loadingDevices" /><RefreshCw v-else />
              </Button>
            </div>
          </Field>

          <Field v-if="supportsNativeUi" orientation="horizontal">
            <Switch id="scan-native" v-model="nativeUi" :disabled="scanning" />
            <FieldLabel for="scan-native">Вікно драйвера сканера</FieldLabel>
          </Field>

          <template v-if="!useNativeUi">
            <Field>
              <FieldLabel for="scan-source">Звідки</FieldLabel>
              <Select v-model="source" :disabled="scanning">
                <SelectTrigger id="scan-source" class="w-full"><SelectValue /></SelectTrigger>
                <SelectContent>
                  <SelectItem v-for="s in sourceOptions" :key="s" :value="s">{{ SOURCE_LABELS[s] }}</SelectItem>
                </SelectContent>
              </Select>
            </Field>
            <Field>
              <FieldLabel for="scan-dpi">Роздільність</FieldLabel>
              <Select v-model="dpi" :disabled="scanning">
                <SelectTrigger id="scan-dpi" class="w-full"><SelectValue /></SelectTrigger>
                <SelectContent>
                  <SelectItem v-for="d in dpiOptions" :key="d" :value="String(d)">{{ d }} dpi</SelectItem>
                </SelectContent>
              </Select>
            </Field>
            <Field>
              <FieldLabel for="scan-color">Колір</FieldLabel>
              <Select v-model="color" :disabled="scanning">
                <SelectTrigger id="scan-color" class="w-full"><SelectValue /></SelectTrigger>
                <SelectContent>
                  <SelectItem v-for="c in colorOptions" :key="c" :value="c">{{ COLOR_LABELS[c] }}</SelectItem>
                </SelectContent>
              </Select>
            </Field>
          </template>

          <Field v-if="!imageOnly">
            <FieldLabel for="scan-format">Зберегти як</FieldLabel>
            <Select v-model="format" :disabled="finishing">
              <SelectTrigger id="scan-format" class="w-full"><SelectValue /></SelectTrigger>
              <SelectContent>
                <SelectItem value="pdf">PDF — один файл</SelectItem>
                <SelectItem value="jpeg">JPEG — зображення</SelectItem>
              </SelectContent>
            </Select>
            <FieldDescription v-if="onlyFirstPage && pageCount > 1">
              Сюди можна додати один файл — піде лише перша сторінка.
            </FieldDescription>
          </Field>
          <FieldDescription v-else-if="onlyFirstPage && pageCount > 1">
            Поле приймає одне зображення — піде лише перша сторінка.
          </FieldDescription>
        </FieldGroup>

        <Button :disabled="!device || scanning" @click="scan">
          <Spinner v-if="scanning" /><FileScan v-else />
          {{ scanning ? 'Сканування…' : pageCount ? 'Ще сторінку' : 'Сканувати' }}
        </Button>
        <p v-if="error" class="text-sm text-destructive">{{ error }}</p>
      </aside>

      <section class="min-h-48 flex-1 overflow-y-auto rounded-md border bg-muted/40 p-3">
        <div v-if="!pageCount && !scanning" class="flex h-full items-center justify-center p-6 text-center text-sm text-muted-foreground">
          Покладіть документ у сканер і натисніть «Сканувати».
          Кожне наступне натискання додає сторінки до цього ж документа.
        </div>
        <div v-else class="grid grid-cols-[repeat(auto-fill,minmax(9rem,1fr))] gap-3">
          <figure v-for="(url, i) in thumbs" :key="url" class="group relative flex flex-col gap-1">
            <img :src="url" :alt="`Сторінка ${i + 1}`"
              class="w-full rounded-sm border bg-white object-contain shadow-xs">
            <figcaption class="text-center text-xs text-muted-foreground">
              {{ i + 1 }}<span v-if="onlyFirstPage && i > 0"> · не піде</span>
            </figcaption>
            <Button variant="secondary" size="icon-sm" :aria-label="`Прибрати сторінку ${i + 1}`" :disabled="scanning"
              class="absolute top-1 right-1 opacity-0 shadow-sm transition-opacity group-hover:opacity-100 focus-visible:opacity-100"
              @click="removePage(i)">
              <Trash2 />
            </Button>
          </figure>
          <div v-if="scanning" class="flex aspect-[1/1.414] flex-col items-center justify-center gap-2 rounded-sm border border-dashed bg-background text-xs text-muted-foreground">
            <Spinner /> Сканування…
          </div>
        </div>
      </section>
    </div>

    <div class="flex shrink-0 flex-wrap items-center gap-2 p-4">
      <Button variant="ghost" size="sm" class="text-muted-foreground" :disabled="scanning" @click="emit('unpair')">
        <Unplug /> Від’єднати браузер
      </Button>
      <div class="flex-1" />
      <Button variant="outline" @click="emit('cancel')">Скасувати</Button>
      <Button :disabled="!canAdd" @click="add">
        <Spinner v-if="finishing" /> {{ addLabel }}
      </Button>
    </div>
  </div>
</template>
