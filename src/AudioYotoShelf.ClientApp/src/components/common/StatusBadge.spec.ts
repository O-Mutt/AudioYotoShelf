import { mount } from '@vue/test-utils'
import { describe, expect, it } from 'vitest'
import StatusBadge, { toneFromColour } from '@/components/common/StatusBadge.vue'

describe('StatusBadge', () => {
  it.each([
    ['success', 'bg-yoto-green/15', 'text-yoto-green-dark'],
    ['info', 'bg-yoto-blue/10', 'text-yoto-blue-dark'],
    ['warning', 'bg-yoto-orange/15', 'text-yoto-orange-dark'],
    ['danger', 'bg-yoto-red/10', 'text-yoto-red'],
    ['neutral', 'bg-gray-100', 'text-gray-700'],
  ] as const)('draws the %s tone with %s and %s', (tone, bg, text) => {
    const wrapper = mount(StatusBadge, { props: { tone }, slots: { default: 'On 2 cards' } })

    expect(wrapper.text()).toBe('On 2 cards')
    expect(wrapper.attributes('data-tone')).toBe(tone)
    expect(wrapper.classes()).toEqual(expect.arrayContaining([bg, text, 'rounded-full']))
  })

  it('is neutral and small unless told otherwise', () => {
    const wrapper = mount(StatusBadge, { slots: { default: 'Not on cards' } })

    expect(wrapper.attributes('data-tone')).toBe('neutral')
    expect(wrapper.classes()).toEqual(expect.arrayContaining(['text-xs', 'px-2']))
  })

  it('draws the larger size with text-sm', () => {
    const wrapper = mount(StatusBadge, { props: { size: 'md' }, slots: { default: 'x' } })

    expect(wrapper.classes()).toEqual(expect.arrayContaining(['text-sm', 'px-3']))
  })

  it('maps the colour names the badge utils return to tones', () => {
    expect(toneFromColour('green')).toBe('success')
    expect(toneFromColour('blue')).toBe('info')
    expect(toneFromColour('amber')).toBe('warning')
    expect(toneFromColour('red')).toBe('danger')
    expect(toneFromColour('gray')).toBe('neutral')
  })
})
