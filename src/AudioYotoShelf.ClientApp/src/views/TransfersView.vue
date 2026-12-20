<script setup lang="ts">
import { nextTick, onMounted, onUnmounted, ref, computed, watch } from 'vue'
import { useConnectionStore } from '@/stores/connectionStore'
import { useSignalR } from '@/composables/useSignalR'
import { useToast } from '@/composables/useToast'
import { useConfirm } from '@/composables/useConfirm'
import TransferTracks from '@/components/transfers/TransferTracks.vue'
import LoadingState from '@/components/common/LoadingState.vue'
import LoadError from '@/components/common/LoadError.vue'
import StatusBadge, {
  toneFromColour,
  type StatusBadgeTone,
} from '@/components/common/StatusBadge.vue'
import { cardSetApi, transferApi } from '@/services/api'
import { cardSetQueryFor, timeAgo } from '@/utils/cardSetSends'
import { errorMessage } from '@/utils/errors'
import { deriveTrackRows } from '@/utils/trackStates'
import {
  cardSetPhase,
  currentTrackProgress,
  lastProgressMs,
  noProgressWarning,
  sinceText,
} from '@/utils/transferProgress'
import {
  isActiveTransfer as isActive,
  TRANSFER_STATUS_OPTIONS,
  transferStatusLabel as statusLabel,
  transferStatusTone as statusTone,
} from '@/utils/transferStatus'
import type {
  CardSetSend,
  CardSetStatus,
  FailedTrackAction,
  PlaylistStatus,
  TransferResponse,
  TransferStatus,
} from '@/types'

const connectionStore = useConnectionStore()
const {
  progressUpdates,
  trackStates,
  joinTransfer,
  leaveTransfer,
  connect,
  listChangedAt,
  cardSetUpdate,
  joinCardSet,
  leaveCardSet,
  isConnected,
  reconnectedAt,
  stopReconnecting,
} = useSignalR()
const toast = useToast()
const { confirm } = useConfirm()

const transfers = ref<TransferResponse[]>([])
const totalTransfers = ref(0)
const currentPage = ref(0)
const isLoading = ref(true)
// The card sets wait for the first load too, so they do not show above a spinner.
const hasLoaded = ref(false)
const loadError = ref<string | null>(null)
const filterStatus = ref<TransferStatus | ''>('')
// Read by the page's one polite live region. Only ends are announced, never a percent.
const announcement = ref('')

// Series card sets send as playlists, not CardTransfers, so they are read and shown separately.
const cardSets = ref<CardSetSend[]>([])
// Complete sets idle past the server's recent window are only counted until asked for.
const olderSetCount = ref(0)
const showOlderSets = ref(false)
const expandedSets = ref<Record<string, boolean>>({})
const joinedSets = new Set<string>()
// Transfer groups this page joined. Each is left once its transfer ends, leaves the page, or the
// page closes, so the hub client does not keep rejoining it after every reconnect.
const joinedTransfers = new Set<string>()

// When this page last heard from each transfer, and what it said, e.g. "Cutting chapter 12 of 39".
// The stored step and time from the API stand in until the first live message.
const lastUpdateTime = ref<Record<string, number>>({})
const liveStep = ref<Record<string, string | null>>({})
const now = ref(Date.now())
let nowTimer: ReturnType<typeof setInterval>

// Without the hub no progress is pushed, so the page reads it from the API until the hub is back.
const POLL_WHILE_DISCONNECTED_MS = 15_000
let pollTimer: ReturnType<typeof setInterval> | null = null
let unmounted = false
const liveUpdatesPaused = computed(() => hasLoaded.value && !isConnected.value)
const showCardSets = computed(
  () =>
    hasLoaded.value && !loadError.value && (cardSets.value.length > 0 || olderSetCount.value > 0),
)

onMounted(async () => {
  // Connect up front so we receive list-changed broadcasts even with no active transfers.
  await connect()
  await Promise.all([loadTransfers(), loadCardSets()])
  hasLoaded.value = true
  nowTimer = setInterval(() => {
    now.value = Date.now()
  }, 10_000)
})

function refreshQuietly() {
  // A refresh nobody asked for keeps the list on screen instead of flashing the spinner.
  void loadTransfers(currentPage.value, { quiet: true })
  void loadCardSets()
}

watch(liveUpdatesPaused, (paused) => {
  if (paused && !pollTimer && !unmounted) {
    pollTimer = setInterval(refreshQuietly, POLL_WHILE_DISCONNECTED_MS)
  } else if (!paused && pollTimer) {
    clearInterval(pollTimer)
    pollTimer = null
  }
})

// Pushes sent while the hub was down are lost, so read the page once when it comes back.
watch(reconnectedAt, () => {
  if (hasLoaded.value) refreshQuietly()
})

// A transfer or a card set send was queued or ended (possibly from another page) — refresh both.
watch(listChangedAt, refreshQuietly)

// What was heard live goes stale while the hub is down; the stored values read by the polls take over.
watch(liveUpdatesPaused, (paused) => {
  if (!paused) return
  liveStep.value = {}
  lastUpdateTime.value = {}
})

onUnmounted(() => {
  unmounted = true
  clearInterval(nowTimer)
  if (pollTimer) clearInterval(pollTimer)
  stopReconnecting()
  for (const id of [...joinedSets]) void leaveSet(id)
  for (const id of [...joinedTransfers]) void unwatchTransfer(id)
})

watch(cardSetUpdate, (update) => {
  if (!update) return
  const set = cardSets.value.find((s) => s.id === update.cardSetId)
  const card = set?.cards.find((c) => c.playlistId === update.playlistId)
  if (!set || !card) return
  now.value = Date.now()
  if (update.currentStep) {
    // A step push says what a sending card is doing. It can arrive after the push that the card is
    // on Yoto, so it only moves a queued card on and never takes a card back from another status.
    if (card.status === 'Queued') card.status = 'Transferring'
    if (card.status !== 'Transferring') return
    card.currentStep = update.currentStep
    card.lastProgressAt = new Date(now.value).toISOString()
    return
  }
  const wasDone = set.cards.every((c) => c.status === 'Transferred')
  const cardWasFailed = card.status === 'Failed'
  card.status = update.status
  card.errorMessage = update.errorMessage
  if (update.status === 'Transferring') card.lastProgressAt = new Date(now.value).toISOString()
  else card.currentStep = null
  set.sentCount = set.cards.filter((c) => c.status === 'Transferred').length
  if (update.status === 'Failed' && !cardWasFailed) void announce(`${card.title} failed`)
  else if (!wasDone && set.sentCount === set.cards.length) void announce(`${set.name} is on Yoto`)
  set.lastActivityAt = new Date(now.value).toISOString()
})

function onFilterChange() {
  void loadTransfers(0)
  void loadCardSets()
}

function resetFilter() {
  filterStatus.value = ''
  onFilterChange()
}

const filterLabel = computed(() =>
  filterStatus.value ? statusLabel(filterStatus.value).toLowerCase() : '',
)

async function announce(message: string) {
  // Clearing first makes a screen reader read a message again even when the text repeats.
  announcement.value = ''
  await nextTick()
  announcement.value = message
}

watch(
  progressUpdates,
  (updates) => {
    for (const [id, update] of updates) {
      const transfer = transfers.value.find((t) => t.id === id)
      if (transfer) {
        if (update.status !== transfer.status) {
          if (update.status === 'Completed') void announce(`${transfer.bookTitle} is on Yoto`)
          else if (update.status === 'Failed') void announce(`${transfer.bookTitle} failed`)
        }
        transfer.status = update.status
        transfer.progressPercent = update.progressPercent
        transfer.errorMessage = update.errorMessage
        liveStep.value[id] = update.currentStep
        lastUpdateTime.value[id] = Date.now()
        now.value = Date.now()
      }
    }
  },
  { deep: true },
)

async function loadTransfers(page = 0, { quiet = false } = {}) {
  if (!connectionStore.userConnectionId) return
  if (!quiet) {
    isLoading.value = true
    loadError.value = null
  }
  try {
    const { data } = await transferApi.getTransfers(page, 20, filterStatus.value || undefined)
    transfers.value = data.results
    totalTransfers.value = data.total
    currentPage.value = page
    // Subscribe to live SignalR updates for the active transfers on this page, and drop the rest
    // (joinTransfer opens the connection if needed).
    const active = new Set(transfers.value.filter((t) => isActive(t.status)).map((t) => t.id))
    for (const id of active) {
      if (!joinedTransfers.has(id)) await watchTransfer(id)
    }
    for (const id of [...joinedTransfers]) {
      if (!active.has(id)) await unwatchTransfer(id)
    }
  } catch (err: unknown) {
    // A quiet refresh that fails keeps the list it has; the next list change tries again.
    if (!quiet) loadError.value = `Could not load transfers: ${errorMessage(err)}`
  } finally {
    if (!quiet) isLoading.value = false
  }
}

const results = ref<HTMLElement | null>(null)

// After Previous or Next the new page loads at the old scroll position, the pagination row at the
// bottom. Move to the top of the list once it is in, so the next Tab starts there.
async function goToPage(page: number) {
  await loadTransfers(page)
  await nextTick()
  const el = results.value
  if (!el) return
  el.scrollIntoView?.({ block: 'start' })
  el.focus({ preventScroll: true })
}

function reload() {
  void loadTransfers(currentPage.value)
  void loadCardSets()
}

async function loadCardSets() {
  if (!connectionStore.userConnectionId) return
  const query = cardSetQueryFor(filterStatus.value)
  try {
    const data = query ? (await cardSetApi.sends(query.status, showOlderSets.value)).data : null
    cardSets.value = data?.sets ?? []
    olderSetCount.value = data?.olderCount ?? 0
  } catch {
    // The book transfers still load; the sets show again on the next list change.
    return
  }
  const sending = new Set(cardSets.value.filter((s) => s.status === 'Sending').map((s) => s.id))
  for (const id of sending) {
    if (!joinedSets.has(id)) await joinSet(id)
  }
  for (const id of [...joinedSets]) {
    if (!sending.has(id)) await leaveSet(id)
  }
}

async function joinSet(cardSetId: string) {
  try {
    await joinCardSet(cardSetId)
    joinedSets.add(cardSetId)
  } catch {
    /* the list still refreshes when the send ends */
  }
  // The page may have closed while the join was on its way.
  if (unmounted) await leaveSet(cardSetId)
}

async function watchTransfer(transferId: string) {
  await joinTransfer(transferId)
  joinedTransfers.add(transferId)
  if (unmounted) await unwatchTransfer(transferId)
}

async function unwatchTransfer(transferId: string) {
  joinedTransfers.delete(transferId)
  try {
    await leaveTransfer(transferId)
  } catch {
    /* nothing to undo */
  }
}

async function leaveSet(cardSetId: string) {
  joinedSets.delete(cardSetId)
  try {
    await leaveCardSet(cardSetId)
  } catch {
    /* nothing to undo */
  }
}

function toggleOlderSets() {
  showOlderSets.value = !showOlderSets.value
  void loadCardSets()
}

function isWaiting(cardSetId: string): boolean {
  return cardSetProgress.value[cardSetId]?.waiting ?? false
}

function toggleSet(cardSetId: string) {
  expandedSets.value[cardSetId] = !expandedSets.value[cardSetId]
}

function setStatusTone(status: CardSetStatus): StatusBadgeTone {
  const map: Record<CardSetStatus, StatusBadgeTone> = {
    Sending: 'info',
    NeedsAttention: 'danger',
    Complete: 'success',
    Draft: 'neutral',
  }
  return map[status]
}

const setCardsId = (cardSetId: string) => `card-set-cards-${cardSetId}`

function setStatusLabel(status: CardSetStatus): string {
  const map: Record<CardSetStatus, string> = {
    Sending: 'Sending',
    NeedsAttention: 'Needs attention',
    Complete: 'Complete',
    // Only sets with a card sent are listed, so a draft set here is part-way onto Yoto.
    Draft: 'Partly sent',
  }
  return map[status]
}

function cardStatusLabel(status: PlaylistStatus): string {
  const map: Record<PlaylistStatus, string> = {
    Draft: 'Not sent',
    Queued: 'Queued',
    Transferring: 'Sending…',
    Transferred: 'On Yoto',
    Failed: 'Failed',
  }
  return map[status]
}

function cardStatusColor(status: PlaylistStatus): string {
  const map: Record<PlaylistStatus, string> = {
    Draft: 'text-gray-500',
    Queued: 'text-gray-600',
    Transferring: 'text-yoto-blue-dark',
    Transferred: 'text-yoto-green-dark',
    Failed: 'text-yoto-red',
  }
  return map[status]
}

// The server reopened the transfer as Pending and queued its job; the list shows that now and
// subscribes for the live updates the job will push.
async function showRequeued(transferId: string) {
  const t = transfers.value.find((x) => x.id === transferId)
  if (t) {
    t.status = 'Pending'
    t.progressPercent = 0
    t.errorMessage = null
    t.currentStep = null
    t.lastProgressAt = null
    t.failedTrack = null
    delete liveStep.value[transferId]
    delete lastUpdateTime.value[transferId]
  }
  await watchTransfer(transferId)
}

async function handleRetry(transferId: string, title: string) {
  try {
    await transferApi.retryTransfer(transferId)
    toast.success(`Retry queued for "${title}"`)
    await showRequeued(transferId)
  } catch {
    toast.error('Failed to queue retry')
  }
}

const FAILED_TRACK_ACTION_LABEL: Record<FailedTrackAction, string> = {
  Skip: 'Skip this track',
  Split: 'Split and retry',
}

const FAILED_TRACK_ACTION_DONE: Record<FailedTrackAction, string> = {
  Skip: 'Finishing the card without',
  Split: 'Splitting and sending again',
}

// Says what Split and retry does, on a transfer whose stored error message predates it.
const SPLIT_HELP =
  'Split and retry cuts this track into shorter pieces and sends them. Tracks already on Yoto are not uploaded again.'

async function handleFailedTrack(transfer: TransferResponse, action: FailedTrackAction) {
  const track = transfer.failedTrack
  if (!track) return
  try {
    await transferApi.resolveFailedTrack(transfer.id, action)
    toast.success(
      `${FAILED_TRACK_ACTION_DONE[action]} track ${track.trackNumber} of "${transfer.bookTitle}"`,
    )
    await showRequeued(transfer.id)
  } catch (err) {
    toast.error(
      `Could not ${FAILED_TRACK_ACTION_LABEL[action].toLowerCase()}: ${errorMessage(err)}`,
    )
  }
}

async function handleCancel(transferId: string, title: string) {
  const ok = await confirm({
    title: 'Cancel Transfer',
    message: `Cancel the transfer for "${title}"? Any uploaded tracks will remain on Yoto.`,
    confirmText: 'Cancel Transfer',
    variant: 'danger',
  })
  if (!ok) return

  try {
    await transferApi.cancelTransfer(transferId)
    toast.info(`Transfer cancelled: "${title}"`)
    await loadTransfers(currentPage.value)
  } catch {
    toast.error('Failed to cancel transfer')
  }
}

async function handleDelete(transferId: string, title: string) {
  const ok = await confirm({
    title: 'Delete Transfer',
    message: `Remove the transfer record for "${title}"? This does not delete the Yoto card.`,
    confirmText: 'Delete',
    variant: 'danger',
  })
  if (!ok) return

  try {
    await transferApi.deleteTransfer(transferId)
    transfers.value = transfers.value.filter((t) => t.id !== transferId)
    totalTransfers.value--
    toast.success(`Transfer deleted`)
  } catch {
    toast.error('Failed to delete transfer')
  }
}

const hasCompleted = computed(() => transfers.value.some((t) => t.status === 'Completed'))

// Clears every completed transfer for the user (across all pages); Yoto cards are untouched.
async function handleClearAllCompleted() {
  const ok = await confirm({
    title: 'Clear completed transfers',
    message: 'Remove all completed transfers from your list? Your Yoto cards stay put.',
    confirmText: 'Clear all',
    variant: 'primary',
  })
  if (!ok) return
  try {
    const { data } = await transferApi.clearCompleted()
    toast.success(`Cleared ${data.cleared} completed transfer${data.cleared !== 1 ? 's' : ''}`)
    await loadTransfers(0)
  } catch {
    toast.error('Failed to clear completed transfers')
  }
}

// A completed transfer is a success — "clear" it from the list rather than "delete" it.
async function handleClear(transferId: string, title: string) {
  try {
    await transferApi.deleteTransfer(transferId)
    transfers.value = transfers.value.filter((t) => t.id !== transferId)
    totalTransfers.value--
    toast.success(`Cleared "${title}"`)
  } catch {
    toast.error('Failed to clear transfer')
  }
}

function canRetry(status: TransferStatus): boolean {
  return status === 'Failed' || status === 'Cancelled'
}

function canClear(status: TransferStatus): boolean {
  return status === 'Completed'
}

function canDelete(status: TransferStatus): boolean {
  return status === 'Failed' || status === 'Cancelled'
}

interface ProgressView {
  /** What the run is doing, in words. */
  step: string | null
  /** "Last progress 4m ago", or null when nothing is known yet. */
  lastProgress: string | null
  /** "No progress for 12 minutes" once it has been quiet for 10 minutes. */
  warning: string | null
}

interface TransferProgressView extends ProgressView {
  /** The current track's own bar, while Yoto transcodes it. */
  track: { label: string; percent: number } | null
}

function progressView(step: string | null, lastMs: number | null, waiting: boolean): ProgressView {
  // A queued run has made no progress yet, and may wait behind another for longer than 10 minutes.
  if (waiting) return { step: 'Waiting to start', lastProgress: null, warning: null }
  return {
    step,
    lastProgress: lastMs === null ? null : `Last progress ${sinceText(lastMs, now.value)}`,
    warning: noProgressWarning(lastMs, now.value),
  }
}

const transferProgress = computed<Record<string, TransferProgressView>>(() =>
  Object.fromEntries(
    transfers.value
      .filter((t) => isActive(t.status))
      .map((t) => {
        const rows = deriveTrackRows(t.status, t.tracks, trackStates.value[t.id] ?? {})
        const track = currentTrackProgress(rows)
        const view: TransferProgressView = {
          ...progressView(
            liveStep.value[t.id] ?? t.currentStep,
            lastProgressMs(lastUpdateTime.value[t.id], t.lastProgressAt),
            t.status === 'Pending',
          ),
          track: track && {
            label: `Track ${track.row.number} of ${rows.length}, ${track.row.title}`,
            percent: track.percent,
          },
        }
        return [t.id, view]
      }),
  ),
)

interface CardSetProgressView extends ProgressView {
  /** Every card not yet on Yoto is queued: no worker has taken the set yet. */
  waiting: boolean
}

const cardSetProgress = computed<Record<string, CardSetProgressView | null>>(() =>
  Object.fromEntries(
    cardSets.value.map((set) => {
      const phase = cardSetPhase(set)
      if (!phase) return [set.id, null]
      if (phase.kind === 'waiting')
        return [set.id, { ...progressView(null, null, true), waiting: true }]
      const sending = `Sending card ${phase.position} of ${phase.count}`
      const step = phase.card.currentStep ? `${sending} · ${phase.card.currentStep}` : sending
      const lastMs = lastProgressMs(undefined, phase.card.lastProgressAt)
      return [set.id, { ...progressView(step, lastMs, false), waiting: false }]
    }),
  ),
)

function formatDate(iso: string): string {
  return new Date(iso).toLocaleDateString(undefined, {
    month: 'short',
    day: 'numeric',
    hour: '2-digit',
    minute: '2-digit',
  })
}
</script>

<template>
  <div class="space-y-6">
    <p class="sr-only" aria-live="polite" data-test="live-announcement">{{ announcement }}</p>

    <div class="flex items-center justify-between gap-3 flex-wrap">
      <h1 class="text-2xl font-bold text-gray-900">Transfers</h1>
      <div class="flex items-center gap-3 flex-wrap">
        <button
          v-if="hasCompleted"
          type="button"
          data-test="clear-completed"
          @click="handleClearAllCompleted"
          class="inline-flex min-h-11 items-center rounded px-2 text-sm font-medium text-gray-600 hover:text-gray-800 focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-yoto-blue"
        >
          Clear completed
        </button>
        <div class="flex items-center gap-2">
          <label for="transfer-status-filter" class="text-sm font-medium text-gray-700">
            Status
          </label>
          <select
            id="transfer-status-filter"
            v-model="filterStatus"
            data-test="status-filter"
            @change="onFilterChange"
            class="input-field w-auto"
          >
            <option value="">All statuses</option>
            <option
              v-for="option in TRANSFER_STATUS_OPTIONS"
              :key="option.value"
              :value="option.value"
            >
              {{ option.label }}
            </option>
          </select>
        </div>
      </div>
    </div>

    <!-- The status region stays in the page so a screen reader hears the notice when it appears;
         while empty it is sr-only, which takes it out of the flow and the space-y gap. -->
    <div role="status" data-test="live-updates-status" :class="{ 'sr-only': !liveUpdatesPaused }">
      <p
        v-if="liveUpdatesPaused"
        data-test="live-updates-paused"
        class="flex items-center gap-2 rounded-lg border border-yoto-orange/50 bg-yoto-orange/10 px-3 py-2 text-sm text-gray-700"
      >
        <span
          class="inline-block h-2 w-2 flex-shrink-0 rounded-full bg-yoto-orange"
          aria-hidden="true"
        />
        Live updates paused. Reconnecting…
      </p>
    </div>

    <section v-if="showCardSets" data-test="card-sets" class="space-y-3">
      <h2 class="text-lg font-semibold text-gray-900">Series card sets</h2>
      <div v-for="set in cardSets" :key="set.id" data-test="card-set" class="card p-4">
        <div class="flex items-start justify-between gap-4">
          <!-- A heading around the disclosure button, as on My Yoto Cards: a button may hold only
               phrasing content, so its parts are spans. -->
          <h3 data-test="card-set-heading" class="flex-1 min-w-0">
            <button
              type="button"
              data-test="card-set-toggle"
              class="flex w-full min-w-0 items-start gap-2 rounded text-left focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-yoto-blue"
              :aria-expanded="!!expandedSets[set.id]"
              :aria-controls="setCardsId(set.id)"
              @click="toggleSet(set.id)"
            >
              <span class="block flex-1 min-w-0">
                <span class="flex items-center gap-2 flex-wrap">
                  <span
                    v-if="set.status === 'Sending' && !isWaiting(set.id)"
                    data-test="activity-dot"
                    aria-hidden="true"
                    class="inline-block w-2 h-2 rounded-full bg-yoto-blue animate-pulse motion-reduce:animate-none flex-shrink-0"
                  />
                  <span class="font-medium text-gray-900 truncate">{{ set.name }}</span>
                  <StatusBadge
                    data-test="card-set-status"
                    class="flex-shrink-0"
                    :tone="isWaiting(set.id) ? 'neutral' : setStatusTone(set.status)"
                  >
                    {{ isWaiting(set.id) ? 'Waiting to start' : setStatusLabel(set.status) }}
                  </StatusBadge>
                </span>
                <span
                  class="flex items-center flex-wrap gap-x-4 gap-y-1 text-xs text-gray-500 mt-2"
                >
                  <span data-test="card-set-count">
                    {{ set.sentCount }} of {{ set.cardCount }}
                    {{ set.cardCount === 1 ? 'card' : 'cards' }} sent
                  </span>
                  <time :datetime="set.lastActivityAt" :title="formatDate(set.lastActivityAt)">
                    {{ timeAgo(set.lastActivityAt, now) }}
                  </time>
                </span>
              </span>
              <svg
                xmlns="http://www.w3.org/2000/svg"
                data-test="card-set-chevron"
                class="mt-0.5 h-5 w-5 text-gray-500 transition-transform motion-reduce:transition-none flex-shrink-0"
                :class="{ 'rotate-90': expandedSets[set.id] }"
                viewBox="0 0 20 20"
                fill="currentColor"
                aria-hidden="true"
              >
                <path
                  fill-rule="evenodd"
                  d="M7.21 14.77a.75.75 0 01.02-1.06L11.168 10 7.23 6.29a.75.75 0 111.04-1.08l4.5 4.25a.75.75 0 010 1.08l-4.5 4.25a.75.75 0 01-1.06-.02z"
                  clip-rule="evenodd"
                />
              </svg>
            </button>
          </h3>
          <router-link
            :to="{
              name: 'series-detail',
              params: { seriesId: set.absSeriesId },
              query: { libraryId: set.absLibraryId },
            }"
            data-test="card-set-series"
            class="-mt-3 inline-flex min-h-11 items-center gap-1 text-sm text-yoto-blue hover:underline flex-shrink-0 focus-visible:outline-2 focus-visible:outline-yoto-blue rounded"
          >
            View series <span aria-hidden="true">→</span>
          </router-link>
        </div>

        <!-- Outside the toggle, so the words that change while a card is sent are not its name. -->
        <div
          v-if="cardSetProgress[set.id] && !isWaiting(set.id)"
          class="mt-2 flex flex-wrap items-baseline justify-between gap-x-4 gap-y-1 text-xs"
        >
          <p data-test="card-set-step" class="min-w-0 break-words text-gray-600">
            {{ cardSetProgress[set.id]!.step }}
          </p>
          <p
            v-if="cardSetProgress[set.id]!.warning"
            data-test="no-progress"
            class="font-medium text-yoto-orange-dark"
          >
            {{ cardSetProgress[set.id]!.warning }}
          </p>
          <p
            v-else-if="cardSetProgress[set.id]!.lastProgress"
            data-test="last-progress"
            class="text-gray-500"
          >
            {{ cardSetProgress[set.id]!.lastProgress }}
          </p>
        </div>

        <ol
          v-if="expandedSets[set.id]"
          :id="setCardsId(set.id)"
          data-test="card-set-cards"
          class="mt-3 space-y-2"
        >
          <li
            v-for="card in set.cards"
            :key="card.playlistId"
            data-test="card-set-card"
            class="border-t border-gray-100 pt-2"
          >
            <div class="flex items-center justify-between gap-3 text-sm">
              <span class="text-gray-900 truncate">{{ card.title }}</span>
              <span class="flex items-center gap-3 flex-shrink-0 text-xs">
                <span v-if="card.yotoCardId" class="text-gray-500 font-mono">
                  {{ card.yotoCardId }}
                </span>
                <span
                  data-test="card-status"
                  class="font-medium"
                  :class="cardStatusColor(card.status)"
                >
                  {{ cardStatusLabel(card.status) }}
                </span>
              </span>
            </div>
            <p v-if="card.bookTitles.length" class="text-xs text-gray-500 mt-1">
              {{ card.bookTitles.join(' · ') }}
            </p>
            <p
              v-if="card.status === 'Failed' && card.errorMessage"
              data-test="card-error"
              class="mt-1 text-sm text-yoto-red bg-yoto-red/5 rounded-lg p-2"
            >
              {{ card.errorMessage }}
            </p>
          </li>
        </ol>
      </div>
      <button
        v-if="olderSetCount > 0"
        type="button"
        data-test="older-card-sets"
        class="inline-flex min-h-11 items-center text-sm text-yoto-blue hover:underline"
        @click="toggleOlderSets"
      >
        {{
          showOlderSets
            ? 'Hide older complete sets'
            : `Show ${olderSetCount} older complete ${olderSetCount === 1 ? 'set' : 'sets'}`
        }}
      </button>
    </section>

    <!-- Focused after a page change (goToPage); tabindex -1 keeps it out of the Tab order. -->
    <section
      ref="results"
      tabindex="-1"
      aria-label="Transfers list"
      data-test="transfer-results"
      class="focus:outline-none"
    >
      <LoadingState v-if="isLoading" label="Loading transfers…" />

      <LoadError v-else-if="loadError" :message="loadError" @retry="reload" />

      <div
        v-else-if="transfers.length === 0 && cardSets.length === 0 && olderSetCount === 0"
        data-test="transfers-empty"
        class="text-center py-12"
      >
        <template v-if="filterStatus">
          <p class="text-gray-600">No transfers are {{ filterLabel }}.</p>
          <button
            type="button"
            data-test="reset-filter"
            class="mt-4 btn-secondary text-sm"
            @click="resetFilter"
          >
            Show all statuses
          </button>
        </template>
        <p v-else class="text-gray-600">
          No transfers yet.
          <router-link
            :to="{ name: 'library' }"
            data-test="browse-library"
            class="font-medium text-yoto-blue hover:underline focus-visible:outline-2 focus-visible:outline-yoto-blue rounded"
            >Browse your library</router-link
          >
          to start transferring books to Yoto cards.
        </p>
      </div>

      <div v-else class="space-y-3">
        <!-- Without it, each book's h3 would read as part of "Series card sets" above. -->
        <h2
          v-if="showCardSets && transfers.length > 0"
          data-test="single-books-heading"
          class="text-lg font-semibold text-gray-900"
        >
          Single books
        </h2>
        <div v-for="transfer in transfers" :key="transfer.id" data-test="transfer" class="card p-4">
          <div class="flex items-start justify-between gap-4">
            <div class="flex-1 min-w-0">
              <!-- Title row -->
              <div class="flex items-center gap-2 flex-wrap">
                <!-- Pulsing dot for active transfers -->
                <span
                  v-if="isActive(transfer.status)"
                  data-test="activity-dot"
                  aria-hidden="true"
                  class="inline-block w-2 h-2 rounded-full bg-yoto-blue animate-pulse motion-reduce:animate-none flex-shrink-0"
                />
                <h3 class="font-medium text-gray-900 truncate">{{ transfer.bookTitle }}</h3>
                <StatusBadge
                  data-test="transfer-status"
                  class="flex-shrink-0"
                  :tone="toneFromColour(statusTone(transfer.status))"
                >
                  {{ statusLabel(transfer.status) }}
                </StatusBadge>
              </div>

              <!-- Author -->
              <p v-if="transfer.bookAuthor" class="text-sm text-gray-500 mt-1">
                {{ transfer.bookAuthor }}
              </p>

              <!-- Meta row -->
              <div class="flex items-center flex-wrap gap-x-4 gap-y-1 text-xs text-gray-500 mt-2">
                <time :datetime="transfer.createdAt" :title="formatDate(transfer.createdAt)">
                  {{ timeAgo(transfer.createdAt, now) }}
                </time>
                <router-link
                  v-if="transfer.seriesName && transfer.absSeriesId && transfer.absLibraryId"
                  data-test="transfer-series"
                  :to="{
                    name: 'series-detail',
                    params: { seriesId: transfer.absSeriesId },
                    query: { libraryId: transfer.absLibraryId },
                  }"
                  class="inline-flex min-h-11 items-center rounded text-yoto-blue hover:underline focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-yoto-blue"
                >
                  {{ transfer.seriesName
                  }}{{ transfer.seriesSequence ? ` #${transfer.seriesSequence}` : '' }}
                </router-link>
                <!-- Transfers made before the series id was stored, and books with no series id, cannot link. -->
                <span v-else-if="transfer.seriesName" data-test="transfer-series">
                  {{ transfer.seriesName
                  }}{{ transfer.seriesSequence ? ` #${transfer.seriesSequence}` : '' }}
                </span>
                <span
                  >Age {{ transfer.ageRange.effectiveMin }}–{{
                    transfer.ageRange.effectiveMax
                  }}</span
                >
                <span data-test="transfer-track-count">
                  {{ transfer.tracks.length }}
                  {{ transfer.tracks.length === 1 ? 'track' : 'tracks' }}
                </span>
              </div>
            </div>

            <!-- Yoto card ID, whole, as a card set shows it -->
            <div class="text-right flex-shrink-0">
              <span
                v-if="transfer.yotoCardId"
                data-test="transfer-card-id"
                class="text-xs text-gray-500 font-mono break-all"
              >
                <span class="sr-only">Yoto card </span>{{ transfer.yotoCardId }}
              </span>
            </div>
          </div>

          <!-- Progress bar for active transfers -->
          <div v-if="isActive(transfer.status)" class="mt-3">
            <div
              role="progressbar"
              aria-valuemin="0"
              aria-valuemax="100"
              :aria-valuenow="transfer.progressPercent"
              :aria-label="`Sending ${transfer.bookTitle} to Yoto`"
              data-test="transfer-progress"
              class="w-full bg-gray-100 rounded-full h-2"
            >
              <div
                class="bg-yoto-blue h-2 rounded-full transition-all duration-300 motion-reduce:transition-none"
                :style="{ width: `${transfer.progressPercent}%` }"
              />
            </div>
            <!-- The current track's own bar: one track can take many minutes at Yoto. -->
            <div
              v-if="transferProgress[transfer.id]?.track"
              role="progressbar"
              aria-valuemin="0"
              aria-valuemax="100"
              :aria-valuenow="transferProgress[transfer.id]!.track!.percent"
              :aria-label="transferProgress[transfer.id]!.track!.label"
              data-test="track-progress"
              class="mt-1 w-full bg-gray-100 rounded-full h-1"
            >
              <div
                class="bg-yoto-blue h-1 rounded-full transition-all duration-300 motion-reduce:transition-none"
                :style="{ width: `${transferProgress[transfer.id]!.track!.percent}%` }"
              />
            </div>
            <p
              v-if="transferProgress[transfer.id]?.step"
              data-test="transfer-step"
              class="mt-1 text-xs text-gray-600 break-words"
            >
              {{ transferProgress[transfer.id]!.step }}
            </p>
            <div class="flex flex-wrap items-baseline justify-between gap-x-4 mt-1 text-xs">
              <p class="text-gray-500">{{ transfer.progressPercent }}%</p>
              <p
                v-if="transferProgress[transfer.id]?.warning"
                data-test="no-progress"
                class="font-medium text-yoto-orange-dark"
              >
                {{ transferProgress[transfer.id]!.warning }}
              </p>
              <p
                v-else-if="transferProgress[transfer.id]?.lastProgress"
                data-test="last-progress"
                class="text-gray-500"
              >
                {{ transferProgress[transfer.id]!.lastProgress }}
              </p>
            </div>
          </div>

          <!-- Each track's own state: open it to see which are done, which Yoto is processing, which wait -->
          <TransferTracks
            :status="transfer.status"
            :tracks="transfer.tracks"
            :live="trackStates[transfer.id] ?? {}"
            class="mt-1"
          />

          <!-- Error message -->
          <p
            v-if="transfer.errorMessage"
            data-test="transfer-error"
            class="mt-2 text-sm text-yoto-red bg-yoto-red/5 rounded-lg p-2"
          >
            {{ transfer.errorMessage }}
          </p>

          <p
            v-if="transfer.status === 'Failed' && transfer.failedTrack?.actions.includes('Split')"
            :id="`failed-track-help-${transfer.id}`"
            data-test="failed-track-help"
            class="mt-1 text-sm text-gray-600"
          >
            {{ SPLIT_HELP }}
          </p>

          <!-- Action buttons: 44px tall, and each names its book for a screen reader. -->
          <div class="mt-1 -ml-2 flex flex-wrap gap-1">
            <template v-if="transfer.status === 'Failed' && transfer.failedTrack">
              <button
                v-for="action in transfer.failedTrack.actions"
                :key="action"
                type="button"
                :data-test="`failed-track-${action.toLowerCase()}`"
                :aria-label="`${FAILED_TRACK_ACTION_LABEL[action]}: track ${transfer.failedTrack.trackNumber} of ${transfer.bookTitle}`"
                :aria-describedby="
                  action === 'Split' ? `failed-track-help-${transfer.id}` : undefined
                "
                @click="handleFailedTrack(transfer, action)"
                class="inline-flex min-h-11 items-center rounded px-2 text-sm font-medium text-yoto-blue hover:text-yoto-blue-dark focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-yoto-blue"
              >
                {{ FAILED_TRACK_ACTION_LABEL[action] }}
              </button>
            </template>
            <button
              v-if="canRetry(transfer.status)"
              type="button"
              data-test="retry-transfer"
              :aria-label="`Retry ${transfer.bookTitle}`"
              @click="handleRetry(transfer.id, transfer.bookTitle)"
              class="inline-flex min-h-11 items-center rounded px-2 text-sm font-medium text-yoto-blue hover:text-yoto-blue-dark focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-yoto-blue"
            >
              Retry
            </button>
            <button
              v-if="isActive(transfer.status)"
              type="button"
              data-test="cancel-transfer"
              :aria-label="`Cancel ${transfer.bookTitle}`"
              @click="handleCancel(transfer.id, transfer.bookTitle)"
              class="inline-flex min-h-11 items-center rounded px-2 text-sm font-medium text-yoto-red hover:text-yoto-red-dark focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-yoto-blue"
            >
              Cancel
            </button>
            <button
              v-if="canClear(transfer.status)"
              type="button"
              data-test="clear-transfer"
              :aria-label="`Clear ${transfer.bookTitle}`"
              @click="handleClear(transfer.id, transfer.bookTitle)"
              class="inline-flex min-h-11 items-center rounded px-2 text-sm font-medium text-gray-600 hover:text-gray-800 focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-yoto-blue"
            >
              Clear
            </button>
            <button
              v-if="canDelete(transfer.status)"
              type="button"
              data-test="delete-transfer"
              :aria-label="`Delete ${transfer.bookTitle}`"
              @click="handleDelete(transfer.id, transfer.bookTitle)"
              class="inline-flex min-h-11 items-center rounded px-2 text-sm font-medium text-gray-600 hover:text-gray-800 focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-yoto-blue"
            >
              Delete
            </button>
            <router-link
              :to="{ name: 'book-detail', params: { itemId: transfer.absLibraryItemId } }"
              data-test="view-in-library"
              :aria-label="`View in library: ${transfer.bookTitle}`"
              class="inline-flex min-h-11 items-center gap-1 rounded px-2 text-sm font-medium text-yoto-blue hover:text-yoto-blue-dark hover:underline focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-yoto-blue"
            >
              View in library <span aria-hidden="true">→</span>
            </router-link>
          </div>
        </div>
      </div>
    </section>

    <!-- Pagination -->
    <div
      v-if="!isLoading && !loadError && totalTransfers > 20"
      data-test="pagination"
      class="flex flex-wrap justify-center items-center gap-2 pt-4"
    >
      <button
        type="button"
        @click="goToPage(currentPage - 1)"
        :disabled="currentPage === 0"
        class="btn-secondary text-sm"
      >
        Previous
      </button>
      <span class="px-2 text-sm text-gray-500 whitespace-nowrap">
        Page {{ currentPage + 1 }} of {{ Math.ceil(totalTransfers / 20) }}
      </span>
      <button
        type="button"
        @click="goToPage(currentPage + 1)"
        :disabled="(currentPage + 1) * 20 >= totalTransfers"
        class="btn-secondary text-sm"
      >
        Next
      </button>
    </div>
  </div>
</template>
