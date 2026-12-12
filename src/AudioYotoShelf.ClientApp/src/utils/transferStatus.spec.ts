import { describe, expect, it } from 'vitest'
import type { TransferStatus } from '@/types'
import { toneFromColour } from '@/components/common/StatusBadge.vue'
import {
  isActiveTransfer,
  TRANSFER_STATUS_OPTIONS,
  transferStatusLabel,
  transferStatusTone,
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

  it('gives StatusBadge a tone: amber to wait, blue to work, then green, red or gray', () => {
    expect(transferStatusTone('Pending')).toBe('amber')
    expect(transferStatusTone('AwaitingTranscode')).toBe('amber')
    for (const s of [
      'DownloadingAudio',
      'UploadingToYoto',
      'GeneratingIcons',
      'CreatingCard',
    ] as const)
      expect(transferStatusTone(s)).toBe('blue')
    expect(transferStatusTone('Completed')).toBe('green')
    expect(transferStatusTone('Failed')).toBe('red')
    expect(transferStatusTone('Cancelled')).toBe('gray')
  })

  it('maps every status onto a StatusBadge tone, so no colour class is written here', () => {
    for (const s of ALL) expect(toneFromColour(transferStatusTone(s))).toBeTruthy()
    expect(toneFromColour(transferStatusTone('Failed'))).toBe('danger')
    expect(toneFromColour(transferStatusTone('Completed'))).toBe('success')
  })

  it('falls back to gray for a status it does not know', () => {
    expect(transferStatusTone('Unknown' as TransferStatus)).toBe('gray')
  })

  it('counts a transfer as active until it completes, fails or is cancelled', () => {
    expect(ALL.filter(isActiveTransfer)).toEqual(ALL.slice(0, 6))
  })
})
