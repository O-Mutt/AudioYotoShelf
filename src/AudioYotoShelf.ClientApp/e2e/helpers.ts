import type { Page } from '@playwright/test'
import type {
  AbsLibraryItem,
  BookDetailResponse,
  TrackMappingResponse,
  TransferResponse,
} from '../src/types'

interface MockOptions {
  isAdmin?: boolean
  /** Report the Hangfire dashboard as turned on, as the server does when it is enabled. */
  hangfireDashboardEnabled?: boolean
  /** Start with a session, so a test can open a page without signing in first. */
  signedIn?: boolean
  /** Fill the library with SAMPLE_BOOKS and SAMPLE_SERIES instead of leaving it empty. */
  withBooks?: boolean
}

export const SAMPLE_BOOKS = [
  {
    id: 'b1',
    ino: '1',
    libraryId: 'lib-1',
    mediaType: 'book',
    numFiles: 1,
    size: 1,
    media: {
      metadata: {
        title: 'The Very Long Title of a Book That Wraps Over Several Lines',
        subtitle: null,
        authors: [{ id: 'a1', name: 'A. Author' }],
        narrators: ['N. Narrator'],
        series: [{ id: 's1', name: 'The Sample Series', sequence: '1' }],
        genres: ['Fantasy'],
        description: 'A book used by the browser tests.',
      },
      duration: 36000,
      numChapters: 2,
      numAudioFiles: 2,
      chapters: [
        { id: 0, title: 'Chapter One', start: 0, end: 1800 },
        { id: 1, title: 'Chapter Two', start: 1800, end: 3600 },
      ],
    },
  },
]

/** A GET /api/libraries/items/:id body, typed against the client so a new required field fails type-check, not a browser test. */
export function bookDetailResponse(
  overrides: Partial<BookDetailResponse> = {},
): BookDetailResponse {
  return {
    item: SAMPLE_BOOKS[0] as unknown as AbsLibraryItem,
    ageSuggestion: null,
    trackSplits: [],
    existingTransfer: null,
    ...overrides,
  }
}

/** One track of a GET /api/transfers body, typed against the client like bookDetailResponse(). */
export function trackResponse(
  index: number,
  overrides: Partial<TrackMappingResponse> = {},
): TrackMappingResponse {
  return {
    id: `track-${index}`,
    chapterTitle: `Chapter ${index + 1}`,
    chapterIndex: index,
    duration: 600,
    isUploaded: true,
    iconUrl: null,
    iconSource: null,
    ...overrides,
  }
}

/** One transfer of a GET /api/transfers body, typed against the client. */
export function transferResponse(overrides: Partial<TransferResponse> = {}): TransferResponse {
  return {
    id: 't1',
    absLibraryItemId: 'b1',
    bookTitle: 'The Sample Book',
    bookAuthor: 'A. Author',
    seriesName: null,
    seriesSequence: null,
    absSeriesId: null,
    absLibraryId: null,
    status: 'Completed',
    progressPercent: 100,
    errorMessage: null,
    ageRange: {
      suggestedMin: 5,
      suggestedMax: 10,
      suggestionReason: 'Default',
      suggestionSource: 'Default',
      overrideMin: null,
      overrideMax: null,
      effectiveMin: 5,
      effectiveMax: 10,
    },
    yotoCardId: 'hLH5V2xQ9',
    createdAt: '2026-12-01T10:00:00Z',
    completedAt: '2026-12-01T10:30:00Z',
    currentStep: null,
    lastProgressAt: null,
    tracks: [],
    ...overrides,
  }
}

export const SAMPLE_SERIES = [
  {
    id: 's1',
    name: 'The Sample Series',
    description: null,
    books: SAMPLE_BOOKS,
    totalDuration: 36000,
  },
]

function adminOverview() {
  return {
    totalUsers: 3,
    absConnectedUsers: 3,
    yotoConnectedUsers: 1,
    adminUsers: 1,
    activeUsers7d: 2,
    activeUsers30d: 3,
    totalLogins: 12,
    logins7d: 4,
    logins30d: 9,
    totalTransfers: 5,
    completedTransfers: 4,
    failedTransfers: 1,
    transferSuccessRate: 80,
    transfers7d: 2,
    totalPlaylists: 1,
  }
}

/**
 * Intercepts every /api/** call so the real SPA can be driven through its journeys without a
 * backend. State (logged-in / not) is tracked across requests so login + logout behave realistically.
 */
export async function mockBackend(page: Page, opts: MockOptions = {}): Promise<void> {
  let connected = Boolean(opts.signedIn)

  await page.route('**/api/**', async (route) => {
    const url = new URL(route.request().url())
    const path = url.pathname
    const method = route.request().method()

    const json = (status: number, body: unknown) =>
      route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(body) })

    if (path === '/api/auth/abs/connect' && method === 'POST') {
      connected = true
      return json(200, {
        userConnectionId: 'conn-1',
        username: 'alice',
        absConnected: true,
        yotoConnected: false,
        defaultLibraryId: 'lib-1',
        libraries: ['lib-1'],
      })
    }

    if (path === '/api/auth/status' && method === 'GET') {
      if (!connected) return json(401, { message: 'no session' })
      return json(200, {
        id: 'conn-1',
        username: 'alice',
        absConnected: true,
        audiobookshelfUrl: 'http://abs.local',
        yotoConnected: false,
        yotoTokenExpiresAt: null,
        defaultLibraryId: 'lib-1',
        defaultMinAge: 5,
        defaultMaxAge: 10,
        isAdmin: Boolean(opts.isAdmin),
        hangfireDashboardEnabled: Boolean(opts.hangfireDashboardEnabled),
      })
    }

    if (path === '/api/auth/logout' && method === 'POST') {
      connected = false
      return json(200, { loggedOut: true })
    }

    if (path === '/api/libraries' && method === 'GET') {
      return json(200, [{ id: 'lib-1', name: 'My Books', mediaType: 'book' }])
    }

    if (opts.withBooks) {
      if (/^\/api\/libraries\/library\/[^/]+\/items$/.test(path))
        return json(200, { results: SAMPLE_BOOKS, total: SAMPLE_BOOKS.length, limit: 100, page: 0 })
      if (/^\/api\/libraries\/library\/[^/]+\/series$/.test(path))
        return json(200, {
          results: SAMPLE_SERIES,
          total: SAMPLE_SERIES.length,
          limit: 100,
          page: 0,
        })
      if (path === '/api/libraries/series/s1') return json(200, SAMPLE_SERIES[0])
      if (path === '/api/libraries/items/b1') return json(200, bookDetailResponse())
    }

    if (path.startsWith('/api/libraries/library/')) {
      return json(200, { results: [], total: 0, limit: 20, page: 0 })
    }

    if (path === '/api/admin/overview') return json(200, adminOverview())
    if (path === '/api/admin/users') return json(200, [])
    if (path === '/api/admin/usage') return json(200, [])

    if (path === '/api/transfers') return json(200, { results: [], total: 0 })

    return json(200, {})
  })
}
