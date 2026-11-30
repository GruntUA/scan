import { describe, expect, it } from 'vitest'
import { colorFromSetting, versionAtLeast } from './agentClient'

describe('versionAtLeast', () => {
  it('compares numeric parts', () => {
    expect(versionAtLeast('0.2.0', '0.1.9')).toBe(true)
    expect(versionAtLeast('0.10.0', '0.9.0')).toBe(true)
    expect(versionAtLeast('0.1.0', '0.2.0')).toBe(false)
  })
  it('treats an empty minimum as any version', () => {
    expect(versionAtLeast('0.0.1', ' ')).toBe(true)
  })
  it('ignores pre-release and build suffixes', () => {
    expect(versionAtLeast('0.2.0-beta', '0.2.0')).toBe(true)
    expect(versionAtLeast('0.2.0+abc', '0.2.1')).toBe(false)
  })
})

describe('colorFromSetting', () => {
  it('maps the Ukrainian setting to the agent word', () => {
    expect(colorFromSetting('Кольоровий')).toBe('color')
    expect(colorFromSetting('Чорно-білий')).toBe('bw')
    expect(colorFromSetting('Сірий')).toBe('gray')
  })
})
