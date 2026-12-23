import type { TrackMappingResponse, TransferStatus } from '@/types'

const SOURCE_LABELS: Record<string, string> = {
  GeminiGenerated: 'Generated',
  YotoPublicLibrary: 'Yoto library',
  YotoLibraryLoose: 'Closest Yoto library icon',
  BookIcon: 'Book icon',
  AudiobookshelfCover: 'Cover',
  UserUploaded: 'Uploaded',
}

/** Where an icon came from, in words; a source this build does not know is "Other", not a guess. */
export function iconSourceLabel(source: string | null | undefined): string {
  if (!source) return 'None'
  return SOURCE_LABELS[source] ?? 'Other'
}

/** The line for a book whose tracks all use one icon, or null when they do not. */
export function sharedIconText(tracksWithIcon: number, distinctIcons: number): string | null {
  return tracksWithIcon >= 2 && distinctIcons === 1
    ? `${tracksWithIcon} tracks share one icon.`
    : null
}

export interface IconSummary {
  tracksWithIcon: number
  distinctIcons: number
  /**
   * Set only for a finished transfer, where a track that has no proper icon means Gemini did not make
   * one. It does not say why: a missing key, the daily limit and failed calls all look the same in storage.
   */
  notMade: string | null
}

export function summariseIcons(
  tracks: TrackMappingResponse[],
  status: TransferStatus,
): IconSummary {
  // An icon can be stored with no URL, so "has an icon" comes from the source, never from the URL.
  const onCard = tracks.filter((t) => !t.skipped)
  const withIcon = onCard.filter((t) => t.iconSource)
  const loose = withIcon.filter((t) => t.iconSource === 'YotoLibraryLoose').length
  const none = onCard.length - withIcon.length

  const total = loose + none
  let notMade: string | null = null
  if (status === 'Completed' && total > 0) {
    // "it" for a lone track keeps the sentence from saying "1 uses".
    const phrase = (n: number, one: string, many: string) =>
      total === 1 ? `it ${one}` : `${n} ${n === 1 ? one : many}`
    const parts = [
      loose > 0
        ? phrase(loose, 'uses the closest Yoto library icon', 'use the closest Yoto library icon')
        : null,
      none > 0 ? phrase(none, 'has none', 'have none') : null,
    ].filter((part): part is string => part !== null)
    notMade = `Gemini did not make an icon for ${total} ${total === 1 ? 'track' : 'tracks'}: ${parts.join(' and ')}.`
  }

  const ids = new Set(withIcon.map((t) => t.iconId ?? t.id))
  return { tracksWithIcon: withIcon.length, distinctIcons: ids.size, notMade }
}
