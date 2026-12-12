import { describe, expect, it } from 'vitest'
import type { TransferStatus } from '@/types'
import {
  isActiveTransfer,
  TRANSFER_STATUS_OPTIONS,
  transferStatusClasses,
  transferStatusLabel,
} from '@/utils/transferStatus'

const ALL: TransferStatus[] = [
  'Pending',
  'DownloadingAudio',
  'UploadingToYoto',
  'AwaitingTranscode',
  'GeneratingIcons',
  'CreatingCard',
  'Completed',
  'Failed',
  'Cancelled',
]

describe('transferStatus', () => {
  it('offers every status in the filter, labelled as the badge labels it', () => {
    expect(TRANSFER_STATUS_OPTIONS.map((o) => o.value)).toEqual(ALL)
    for (const option of TRANSFER_STATUS_OPTIONS) {
      expect(option.label).toBe(transferStatusLabel(option.value))
    }
  })

  it('lists the icon and card steps a transfer can show', () => {
    const labels = TRANSFER_STATUS_OPTIONS.map((o) => o.label)
    expect(labels).toContain('Generating icons')
    expect(labels).toContain('Creating card')
  })

  it('uses the app badge colours: amber to wait, blue to work, then green, red or gray', () => {
    expect(transferStatusClasses('Pending')).toBe('bg-amber-100 text-amber-700')
    expect(transferStatusClasses('AwaitingTranscode')).toBe('bg-amber-100 text-amber-700')
    for (const s of [
      'DownloadingAudio',
      'UploadingToYoto',
      'GeneratingIcons',
      'CreatingCard',
    ] as const)
      expect(transferStatusClasses(s)).toBe('bg-blue-100 text-blue-700')
    expect(transferStatusClasses('Completed')).toBe('bg-green-100 text-green-700')
    expect(transferStatusClasses('Failed')).toBe('bg-red-100 text-red-700')
    expect(transferStatusClasses('Cancelled')).toBe('bg-gray-100 text-gray-600')
  })

  it('uses no one-off badge colour', () => {
    for (const s of ALL) expect(transferStatusClasses(s)).not.toMatch(/yellow|purple|indigo/)
  })

  it('counts a transfer as active until it completes, fails or is cancelled', () => {
    expect(ALL.filter(isActiveTransfer)).toEqual(ALL.slice(0, 6))
  })
})
