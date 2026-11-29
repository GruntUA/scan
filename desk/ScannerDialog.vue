<script setup lang="ts">
/**
 * Діалог «Зі сканера» (file_sources/scanner.ts). Хост завантажує те, що він
 * видає, як будь-який інший файл.
 *
 * Шлях до сканера: налаштування сайту → дозвіл браузера на 127.0.0.1 (Chrome
 * 142+, запит лише з кнопки) → агент знайдено → версія не застара →
 * спарювання кодом з вікна агента → сканування (ScanPanel).
 */
import { computed, nextTick, onMounted, ref, shallowRef, useTemplateRef } from 'vue'
import { REGEXP_ONLY_DIGITS } from 'vue-input-otp'
import { Download, MonitorSmartphone, RefreshCw, ScanLine, ShieldAlert } from '@lucide/vue'
import type { FileSourceProps } from '@/core/defineFileSource'
import { Button } from '@/components/ui/button'
import { Empty, EmptyContent, EmptyDescription, EmptyHeader, EmptyMedia, EmptyTitle } from '@/components/ui/empty'
import { InputOTP, InputOTPGroup, InputOTPSeparator, InputOTPSlot } from '@/components/ui/input-otp'
import { Spinner } from '@/components/ui/spinner'
import {
  Agent,
  type AgentStatus,
  type ClientSettings,
  clientSettings,
  forgetToken,
  loopbackPermission,
  versionAtLeast,
} from './agentClient'
import ScanPanel from './ScanPanel.vue'

const props = defineProps<FileSourceProps>()
const emit = defineEmits<{ files: [File[]]; cancel: [] }>()

type Stage = 'loading' | 'connect' | 'denied' | 'missing' | 'outdated' | 'pair' | 'ready' | 'error'

const stage = ref<Stage>('loading')
const settings = ref<ClientSettings | null>(null)
const agentStatus = ref<AgentStatus | null>(null)
const error = ref('')
const busy = ref(false)
const pairingId = ref('')
const code = ref('')

// Клас, не стан: без глибокої реактивності (shallowRef для шаблону).
let agent: Agent | null = null
const agentRef = shallowRef<Agent | null>(null)

const root = useTemplateRef<HTMLElement>('root')

/** Поле коду: `autofocus` не діє на поле, що з’являється вже у відкритому діалозі. */
async function focusCode() {
  await nextTick()
  root.value?.querySelector<HTMLInputElement>('input[data-input-otp]')?.focus()
}

const installerUrl = computed(() => settings.value?.installer_url || '')

/** Звертається до агента; викликати з жесту, якщо дозвіл ще не дано. */
async function probe() {
  if (!agent || !settings.value) return
  busy.value = true
  try {
    const status = await agent.status()
    agentStatus.value = status
    if (!status) {
      // Відмова в дозволі теж виглядає як «немає агента» — розрізняємо тут.
      stage.value = (await loopbackPermission()) === 'denied' ? 'denied' : 'missing'
    } else if (!versionAtLeast(status.version, settings.value.min_agent_version)) {
      stage.value = 'outdated'
    } else {
      stage.value = status.paired ? 'ready' : 'pair'
    }
  } finally {
    busy.value = false
  }
}

async function startPairing() {
  if (!agent) return
  busy.value = true
  error.value = ''
  try {
    pairingId.value = await agent.startPairing()
    code.value = ''
  } catch (e) {
    error.value = `Не вдалося почати спарювання: ${(e as Error).message}`
  } finally {
    busy.value = false
  }
  if (pairingId.value) await focusCode()
}

async function confirmPairing() {
  if (!agent || code.value.length < 6) return
  busy.value = true
  error.value = ''
  try {
    await agent.confirmPairing(pairingId.value, code.value)
    pairingId.value = ''
    await probe()
  } catch {
    error.value = 'Код не підійшов. Перевірте код у вікні агента або почніть спарювання знову.'
    code.value = ''
  } finally {
    busy.value = false
  }
  if (stage.value === 'pair') await focusCode()
}

async function unpair() {
  await agent?.unpair().catch(() => undefined)
  pairingId.value = ''
  stage.value = 'pair'
}

/** Агент відкликав токен цього браузера (від’єднано в треї, перевстановлено). */
function reconnect() {
  forgetToken()
  pairingId.value = ''
  error.value = 'Агент більше не знає цей браузер — спаруйте його ще раз.'
  stage.value = 'pair'
}

onMounted(async () => {
  try {
    settings.value = await clientSettings()
  } catch (e) {
    error.value = (e as Error).message
    stage.value = 'error'
    return
  }
  agent = new Agent(settings.value.agent_port)
  agentRef.value = agent
  const permission = await loopbackPermission()
  if (permission === 'denied') stage.value = 'denied'
  // Запит дозволу — лише з кнопки: без жесту Chrome не покаже питання.
  else if (permission === 'prompt') stage.value = 'connect'
  else await probe()
})
</script>

<template>
  <div ref="root" class="flex min-h-0 flex-1 flex-col gap-4 px-4 pb-4">
    <div v-if="stage === 'loading'" class="flex flex-1 items-center justify-center">
      <Spinner />
    </div>

    <Empty v-else-if="stage === 'connect'" class="flex-1">
      <EmptyHeader>
        <EmptyMedia variant="icon"><ScanLine /></EmptyMedia>
        <EmptyTitle>Підключення до сканера</EmptyTitle>
        <EmptyDescription>
          Браузер спитає дозвіл на доступ до програм на цьому комп’ютері — дозвольте його,
          щоб сайт побачив агент сканування.
        </EmptyDescription>
      </EmptyHeader>
      <EmptyContent>
        <Button :disabled="busy" @click="probe">
          <Spinner v-if="busy" /> Підключитися
        </Button>
      </EmptyContent>
    </Empty>

    <Empty v-else-if="stage === 'denied'" class="flex-1">
      <EmptyHeader>
        <EmptyMedia variant="icon"><ShieldAlert /></EmptyMedia>
        <EmptyTitle>Браузер заборонив доступ до агента</EmptyTitle>
        <EmptyDescription>
          Натисніть значок ліворуч від адреси сайту → «Налаштування сайту» → «Доступ до
          локальної мережі» (або «Програми на цьому пристрої») → «Дозволити», і перезавантажте сторінку.
        </EmptyDescription>
      </EmptyHeader>
      <EmptyContent>
        <Button variant="outline" :disabled="busy" @click="probe"><RefreshCw /> Перевірити ще раз</Button>
      </EmptyContent>
    </Empty>

    <Empty v-else-if="stage === 'missing'" class="flex-1">
      <EmptyHeader>
        <EmptyMedia variant="icon"><MonitorSmartphone /></EmptyMedia>
        <EmptyTitle>Агент сканування не знайдено</EmptyTitle>
        <EmptyDescription>
          Щоб сканувати, на комп’ютері має працювати програма «Ґрунт Сканер» (значок у треї).
          Встановіть її або запустіть, потім перевірте ще раз.
        </EmptyDescription>
      </EmptyHeader>
      <EmptyContent class="flex-row justify-center">
        <Button v-if="installerUrl" as="a" :href="installerUrl" target="_blank" rel="noopener">
          <Download /> Завантажити агент
        </Button>
        <Button variant="outline" :disabled="busy" @click="probe"><RefreshCw /> Перевірити ще раз</Button>
      </EmptyContent>
      <p v-if="!installerUrl" class="text-xs text-muted-foreground">
        Посилання на інсталятор не задано в «Налаштуваннях сканування» — зверніться до адміністратора.
      </p>
    </Empty>

    <Empty v-else-if="stage === 'outdated'" class="flex-1">
      <EmptyHeader>
        <EmptyMedia variant="icon"><Download /></EmptyMedia>
        <EmptyTitle>Оновіть агент сканування</EmptyTitle>
        <EmptyDescription>
          Встановлено версію {{ agentStatus?.version }}, потрібна щонайменше
          {{ settings?.min_agent_version }}.
        </EmptyDescription>
      </EmptyHeader>
      <EmptyContent class="flex-row justify-center">
        <Button v-if="installerUrl" as="a" :href="installerUrl" target="_blank" rel="noopener">
          <Download /> Завантажити оновлення
        </Button>
        <Button variant="outline" :disabled="busy" @click="probe"><RefreshCw /> Перевірити ще раз</Button>
      </EmptyContent>
    </Empty>

    <Empty v-else-if="stage === 'pair'" class="flex-1">
      <EmptyHeader>
        <EmptyMedia variant="icon"><ScanLine /></EmptyMedia>
        <EmptyTitle>Спарювання з агентом</EmptyTitle>
        <EmptyDescription v-if="!pairingId">
          Один раз для цього браузера: агент покаже код у своєму вікні, а ви введете його тут.
        </EmptyDescription>
        <EmptyDescription v-else>Введіть 6 цифр із вікна агента сканування.</EmptyDescription>
      </EmptyHeader>
      <EmptyContent>
        <Button v-if="!pairingId" :disabled="busy" @click="startPairing">
          <Spinner v-if="busy" /> Почати спарювання
        </Button>
        <template v-else>
          <InputOTP v-model="code" :maxlength="6" :pattern="REGEXP_ONLY_DIGITS" :disabled="busy"
            @complete="confirmPairing">
            <InputOTPGroup>
              <InputOTPSlot v-for="i in 3" :key="i" :index="i - 1" />
            </InputOTPGroup>
            <InputOTPSeparator />
            <InputOTPGroup>
              <InputOTPSlot v-for="i in 3" :key="i" :index="i + 2" />
            </InputOTPGroup>
          </InputOTP>
          <Button variant="link" size="sm" :disabled="busy" @click="startPairing">Новий код</Button>
        </template>
        <p v-if="error" class="text-sm text-destructive">{{ error }}</p>
      </EmptyContent>
    </Empty>

    <ScanPanel v-else-if="stage === 'ready' && agentRef && settings" :agent="agentRef" :settings="settings"
      :image-only="props.imageOnly" :multiple="props.multiple" class="-mx-4 -mb-4"
      @files="(files) => emit('files', files)" @cancel="emit('cancel')" @reconnect="reconnect" @unpair="unpair" />

    <Empty v-else class="flex-1">
      <EmptyHeader>
        <EmptyTitle>Не вдалося завантажити налаштування сканування</EmptyTitle>
        <EmptyDescription>{{ error }}</EmptyDescription>
      </EmptyHeader>
    </Empty>

    <div v-if="stage !== 'ready'" class="flex shrink-0 justify-end gap-2">
      <Button variant="outline" @click="emit('cancel')">Скасувати</Button>
    </div>
  </div>
</template>
