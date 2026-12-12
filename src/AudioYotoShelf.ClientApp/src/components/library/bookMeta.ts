import type { AbsLibraryItem } from '@/types'

export function formatDuration(seconds: number): string {
  const h = Math.floor(seconds / 3600)
  const m = Math.floor((seconds % 3600) / 60)
  return h > 0 ? `${h}h ${m}m` : `${m}m`
}

export function bookTitle(item: AbsLibraryItem): string {
  return item.media?.metadata?.title ?? 'Unknown'
}

export function bookAuthors(item: AbsLibraryItem): string {
  return item.media?.metadata?.authors?.map((a) => a.name).join(', ') ?? ''
}

/** The first series a book belongs to, if any; a book in several series lists the rest on its detail page. */
export function bookSeries(item: AbsLibraryItem): { name: string; sequence: string | null } | null {
  const first = item.media?.metadata?.series?.[0]
  return first ? { name: first.name, sequence: first.sequence } : null
}
