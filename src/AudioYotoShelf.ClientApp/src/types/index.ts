// --- Connection ---

export interface ConnectionStatus {
  id: string
  username: string
  absConnected: boolean
  audiobookshelfUrl: string
  yotoConnected: boolean
  /** Yoto is connected but refused the stored refresh token, so the person must sign in to Yoto again. */
  yotoNeedsReconnect: boolean
  yotoTokenExpiresAt: string | null
  defaultLibraryId: string | null
  defaultMinAge: number
  defaultMaxAge: number
  isAdmin: boolean
  hangfireDashboardEnabled: boolean
}

/** A page the Yoto sign-in can return to, instead of Setup. */
export type YotoReturnPage = 'settings' | 'cards'

/** Why the server refused a Yoto call: Yoto was never connected or was disconnected, or its session ended. */
export type YotoRefusalCode = 'yoto_not_connected' | 'yoto_session_expired'

// --- Admin analytics ---

export interface AdminOverview {
  totalUsers: number
  absConnectedUsers: number
  yotoConnectedUsers: number
  adminUsers: number
  activeUsers7d: number
  activeUsers30d: number
  totalLogins: number
  logins7d: number
  logins30d: number
  totalTransfers: number
  completedTransfers: number
  failedTransfers: number
  transferSuccessRate: number
  transfers7d: number
  totalPlaylists: number
}

export interface AdminUser {
  id: string
  username: string
  isAdmin: boolean
  absConnected: boolean
  yotoConnected: boolean
  createdAt: string
  lastLoginAt: string | null
  loginCount: number
  transferCount: number
}

export interface UsagePoint {
  date: string
  logins: number
  transfers: number
}

/** Either a username + password or an Audiobookshelf API key. */
export interface AbsConnectRequest {
  /** Omitted when the server has its Audiobookshelf URL configured. */
  baseUrl?: string
  username?: string
  password?: string
  apiKey?: string
}

export interface AbsConnectOptions {
  isServerUrlLocked: boolean
}

export interface AbsConnectResponse {
  userConnectionId: string
  username: string
  absConnected: boolean
  yotoConnected: boolean
  defaultLibraryId: string | null
  libraries: string[] | null
}

// --- Libraries ---

export interface AbsLibrary {
  id: string
  name: string
  mediaType: string
}

export interface AbsLibraryItemsResponse {
  results: AbsLibraryItem[]
  total: number
  limit: number
  page: number
}

export interface AbsLibraryItem {
  id: string
  ino: string
  libraryId: string
  mediaType: string
  media: AbsBookMedia | null
  numFiles: number
  size: number
}

export interface AbsBookMedia {
  metadata: AbsBookMetadata
  coverPath: string | null
  audioFiles: AbsAudioFile[]
  chapters: AbsChapter[]
  duration: number
  numTracks: number
  numAudioFiles: number
  numChapters: number
}

export interface AbsBookMetadata {
  title: string | null
  subtitle: string | null
  authors: { id: string; name: string }[]
  narrators: string[]
  series: { id: string; name: string; sequence: string | null }[]
  genres: string[]
  publishedYear: string | null
  publisher: string | null
  description: string | null
  language: string | null
  explicit: boolean
}

export interface AbsAudioFile {
  index: number
  ino: string
  metadata: { filename: string; ext: string; path: string; size: number }
  duration: number
  codec: string
  bitRate: number
  format: string
  size: number
}

export interface AbsChapter {
  id: number
  start: number
  end: number
  title: string
}

// --- Series ---

export interface AbsSeriesResponse {
  results: AbsSeriesItem[]
  total: number
  limit: number
  page: number
}

export interface AbsSeriesItem {
  id: string
  name: string
  description: string | null
  books: AbsSeriesBook[]
  totalDuration: number
}

export interface AbsSeriesBook {
  id: string
  media: AbsBookMedia | null
  sequence: string | null
}

// --- Transfers ---

export type TransferStatus =
  | 'Pending'
  | 'DownloadingAudio'
  | 'UploadingToYoto'
  | 'AwaitingTranscode'
  | 'GeneratingIcons'
  | 'CreatingCard'
  | 'Completed'
  | 'Failed'
  | 'Cancelled'

export interface TransferResponse {
  id: string
  absLibraryItemId: string
  bookTitle: string
  bookAuthor: string | null
  seriesName: string | null
  seriesSequence: number | null
  /** Null on transfers made before the id was stored, and for a book with no series. */
  absSeriesId: string | null
  absLibraryId: string | null
  status: TransferStatus
  progressPercent: number
  errorMessage: string | null
  ageRange: AgeRangeResponse
  yotoCardId: string | null
  createdAt: string
  completedAt: string | null
  /** What a running transfer last said it is doing, stored at most every 30 seconds. */
  currentStep: string | null
  /** When a running transfer last made progress, stored at most every 30 seconds. */
  lastProgressAt: string | null
  tracks: TrackMappingResponse[]
  /** The track Yoto would not transcode, on a transfer that failed on it; null otherwise. */
  failedTrack?: FailedTrackResponse | null
}

/** What can be done about a track Yoto would not transcode, besides Retry. */
export type FailedTrackAction = 'Skip' | 'Split'

export interface FailedTrackResponse {
  trackId: string
  /** 1-based, as the error message counts it. */
  trackNumber: number
  title: string
  duration: number
  sizeBytes: number
  /** Only these are accepted by the server; show a button for each. */
  actions: FailedTrackAction[]
}

export interface AgeRangeResponse {
  suggestedMin: number
  suggestedMax: number
  suggestionReason: string
  suggestionSource: string
  overrideMin: number | null
  overrideMax: number | null
  effectiveMin: number
  effectiveMax: number
}

export interface TrackMappingResponse {
  id: string
  chapterTitle: string
  chapterIndex: number
  duration: number
  isUploaded: boolean
  /** Null with no icon, and also for an icon Yoto holds but gave no URL for: use `iconSource` to tell. */
  iconUrl: string | null
  /**
   * Where the icon came from: GeminiGenerated, YotoPublicLibrary, AudiobookshelfCover, UserUploaded,
   * or BookIcon (made for the book title) and YotoLibraryLoose (the nearest library icon, used when
   * none could be made). Null with no icon.
   */
  iconSource?: string | null
  /** The stored icon's id, so tracks that share one icon can be counted. Null with no icon. */
  iconId?: string | null
  /** The person chose to finish the card without this track. */
  skipped?: boolean
  /** Yoto did not finish transcoding this track, which failed the transfer. */
  transcodeFailed?: boolean
}

/** Where one track is on its way to Yoto, as the server reports it while a transfer runs. */
export type TrackPhase =
  'Downloading' | 'Uploading' | 'Transcoding' | 'Uploaded' | 'Reused' | 'Skipped'

/** The latest thing the server said about one track. `percent` is Yoto's own, while it transcodes. */
export interface TrackLiveState {
  phase: TrackPhase
  percent: number | null
}

export interface TransferProgressUpdate {
  transferId: string
  status: TransferStatus
  progressPercent: number
  currentStep: string | null
  errorMessage: string | null
  trackId?: string | null
  trackPhase?: TrackPhase | null
  trackPercent?: number | null
}

// --- Batch Transfer (Phase 2) ---

export interface BatchTransferResponse {
  batchId: string
  totalBooks: number
  queued: number
  jobIds: string[]
}

// --- Age Suggestion ---

export interface AgeSuggestionResponse {
  suggestedMinAge: number
  suggestedMaxAge: number
  reason: string
  source: string
  signals: { signal: string; value: string; weight: number }[]
}

// --- Book Detail (combined endpoint response) ---

/** A track a book transfer cuts into `parts` pieces to fit Yoto's per-track limit. */
export interface TrackSplitNotice {
  trackNumber: number
  durationSeconds: number
  parts: number
}

export interface BookDetailResponse {
  item: AbsLibraryItem
  ageSuggestion: AgeSuggestionResponse | null
  trackSplits: TrackSplitNotice[]
  existingTransfer: {
    id: string
    status: TransferStatus
    yotoCardId: string | null
    completedAt: string | null
    /** Tracks left on the card, counted by their stored icon. */
    icons: { tracksWithIcon: number; distinctIcons: number }
  } | null
}

// --- Yoto Cards (Phase 5) ---

export interface YotoCardSummary {
  cardId: string
  title: string | null
  metadata: YotoCardMetadata | null
  chapterCount: number
  trackCount: number
  fromAudioYotoShelf: boolean
  sourceBookTitle: string | null
  sourceBookAuthor: string | null
}

export interface YotoCardMetadata {
  author: string | null
  category: string | null
  description: string | null
  genre: string[] | null
  languages: string[] | null
  minAge: number | null
  maxAge: number | null
  readBy: string | null
  cover: { imageL: string | null } | null
}

export interface YotoCardDetail {
  cardId: string
  content: YotoCardContent | null
  metadata: YotoCardMetadata | null
}

export interface YotoCardContent {
  chapters: YotoChapter[]
  playbackType: string | null
}

export interface YotoChapter {
  key: string
  title: string
  tracks: YotoTrack[]
  display: { icon16x16: string | null } | null
}

export interface YotoTrack {
  key: string
  title: string
  trackUrl: string
  format: string | null
  duration: number | null
  fileSize: number | null
}

// --- Series card sets (docs/specs/series-card-sets.md) ---

export type PackingMode = 'Balance' | 'Fill'
export type PlaylistStatus = 'Draft' | 'Queued' | 'Transferring' | 'Transferred' | 'Failed'
export type CardSetStatus = 'Draft' | 'Sending' | 'NeedsAttention' | 'Complete'

export interface CapacitySummary {
  tracks: number
  maxTracks: number
  durationSeconds: number
  maxDurationSeconds: number | null
  bytes: number
  maxBytes: number
  withinLimits: boolean
  exceedsTracks: boolean
  exceedsDuration: boolean
  exceedsBytes: boolean
  firstOverflowItemId: string | null
  messages: string[]
}

export interface CardSetChapter {
  index: number
  title: string
  durationSeconds: number
}

export interface CardSetBook {
  absLibraryItemId: string
  title: string
  sequence: number | null
  durationSeconds: number
  estimatedBytes: number
  split: boolean
  chapters: CardSetChapter[] | null
}

export interface CardSetCard {
  index: number
  firstBookIndex: number
  lastBookIndex: number
  firstChapterIndex: number | null
  lastChapterIndex: number | null
  partNumber: number | null
  partCount: number | null
  title: string
  capacity: CapacitySummary
  playlistId: string | null
  status: PlaylistStatus | null
  locked: boolean
  yotoCardId: string | null
  errorMessage: string | null
}

/** A series book named without its tracks: left out of the plan, or new to the series. */
export interface SeriesBookRef {
  absLibraryItemId: string
  title: string
  sequence: number | null
}

export interface CardSetPlanResponse {
  seriesName: string
  books: CardSetBook[]
  excludedBooks: SeriesBookRef[]
  cards: CardSetCard[]
  withinLimits: boolean
  unsplittableBookIds: string[]
  messages: string[]
}

export interface CardSetResponse {
  id: string
  name: string
  absSeriesId: string
  absLibraryId: string
  packingMode: PackingMode
  excludedItemIds: string[]
  status: CardSetStatus
  books: CardSetBook[]
  cards: CardSetCard[]
  withinLimits: boolean
  messages: string[]
  /** Books new to the series since the set was made; null when the server did not check. */
  newBooks: SeriesBookRef[] | null
}

export interface CardSetSummary {
  id: string
  name: string
  absSeriesId: string
  cardCount: number
  sentCount: number
  status: CardSetStatus
}

/** One card of a sent set on the Transfers page; bookTitles are in card order. */
export interface CardSetSendCard {
  playlistId: string
  index: number
  title: string
  status: PlaylistStatus
  yotoCardId: string | null
  errorMessage: string | null
  transferredAt: string | null
  bookTitles: string[]
  /** What a send of this card last said it is doing, and when it last made progress; stored at most every 30 seconds. */
  currentStep: string | null
  lastProgressAt: string | null
}

/** A set with a card that was ever queued or sent, for the Transfers page. */
export interface CardSetSend {
  id: string
  name: string
  absSeriesId: string
  absLibraryId: string
  status: CardSetStatus
  cardCount: number
  sentCount: number
  lastActivityAt: string
  cards: CardSetSendCard[]
}

/** olderCount: complete sets idle past the recent window; in sets only when asked for. */
export interface CardSetSends {
  sets: CardSetSend[]
  olderCount: number
}

/** Breaks: index of the first book on each card after the first. Split points: per split book, index of the first chapter of each part after the first. */
export interface CardSetLayout {
  breaks: number[]
  splitPoints: Record<string, number[]>
}

/** Card-set state for one series, for the series grid. Any series book not in knownBookIds is new. */
export interface SeriesCardStatus {
  absSeriesId: string
  cardSetId: string
  cardCount: number
  sentCount: number
  sending: boolean
  status: CardSetStatus
  knownBookIds: string[]
}

export interface CardLimits {
  maxTracks: number
  maxTotalBytes: number
  maxTotalDurationSeconds: number | null
  transcodedBitrateKbps: number
}

/**
 * A push with `currentStep` says what a sending card is doing, not that its status changed; it can
 * arrive after the push that the card is on Yoto.
 */
export interface CardSetProgressUpdate {
  cardSetId: string
  playlistId: string
  cardIndex: number | null
  status: PlaylistStatus
  errorMessage: string | null
  currentStep?: string | null
}
