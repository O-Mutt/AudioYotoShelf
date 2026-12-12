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

export const TRANSFER_STATUS_OPTIONS: { value: TransferStatus; label: string }[] = (
  Object.keys(TRANSFER_STATUS) as TransferStatus[]
).map((value) => ({ value, label: TRANSFER_STATUS[value].label }))

export function transferStatusLabel(status: TransferStatus): string {
  return TRANSFER_STATUS[status]?.label ?? status
}

// A colour name, for StatusBadge's toneFromColour, so the badge colours live in one component.
export function transferStatusTone(status: TransferStatus): StatusTone {
  return TRANSFER_STATUS[status]?.tone ?? 'gray'
}

export function isActiveTransfer(status: TransferStatus): boolean {
  return !['Completed', 'Failed', 'Cancelled'].includes(status)
}
