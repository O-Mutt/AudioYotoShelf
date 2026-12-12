import type { TransferStatus } from '@/types'

export type StatusTone = 'amber' | 'blue' | 'green' | 'red' | 'gray'

interface TransferStatusInfo {
  label: string
  tone: StatusTone
}

// One map for the badge and the status filter, so a new status cannot reach one and miss the other.
// Its key order is the filter's option order.
const TRANSFER_STATUS: Record<TransferStatus, TransferStatusInfo> = {
  Pending: { label: 'Pending', tone: 'amber' },
  DownloadingAudio: { label: 'Downloading', tone: 'blue' },
  // Sending each file takes seconds; the minutes are Yoto transcoding it, so say both.
  UploadingToYoto: { label: 'Uploading & transcoding', tone: 'blue' },
  AwaitingTranscode: { label: 'Transcoding', tone: 'amber' },
  GeneratingIcons: { label: 'Generating icons', tone: 'blue' },
  CreatingCard: { label: 'Creating card', tone: 'blue' },
  Completed: { label: 'Completed', tone: 'green' },
  Failed: { label: 'Failed', tone: 'red' },
  Cancelled: { label: 'Cancelled', tone: 'gray' },
}

// The same tints as the Library and Book detail badges, each above 4.5:1.
const TONE_CLASSES: Record<StatusTone, string> = {
  amber: 'bg-amber-100 text-amber-700',
  blue: 'bg-blue-100 text-blue-700',
  green: 'bg-green-100 text-green-700',
  red: 'bg-red-100 text-red-700',
  gray: 'bg-gray-100 text-gray-600',
}

export const TRANSFER_STATUS_OPTIONS: { value: TransferStatus; label: string }[] = (
  Object.keys(TRANSFER_STATUS) as TransferStatus[]
).map((value) => ({ value, label: TRANSFER_STATUS[value].label }))

export function transferStatusLabel(status: TransferStatus): string {
  return TRANSFER_STATUS[status]?.label ?? status
}

export function transferStatusClasses(status: TransferStatus): string {
  return TONE_CLASSES[TRANSFER_STATUS[status]?.tone ?? 'gray']
}

export function isActiveTransfer(status: TransferStatus): boolean {
  return !['Completed', 'Failed', 'Cancelled'].includes(status)
}
