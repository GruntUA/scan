/**
 * «Зі сканера» в кожному меню «додати файл» — див. apps/grunt/frontend/src/core/fileSources.ts.
 */
import { defineFileSource } from '@/core/defineFileSource'
import { ScanLine } from '@lucide/vue'

export default defineFileSource({
  label: 'Зі сканера',
  icon: ScanLine,
  wide: true,
  // Агент — програма для Windows (згодом Linux/macOS); на телефоні й планшеті сканера немає.
  available: () => !/Android|iPhone|iPad|iPod|Mobile/i.test(navigator.userAgent),
  component: () => import('../desk/ScannerDialog.vue'),
})
