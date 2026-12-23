<script setup lang="ts">
import { onMounted, onUnmounted, ref, computed, watch } from 'vue'
import { useRouter, type RouteLocationRaw } from 'vue-router'
import { useLibraryStore } from '@/stores/libraryStore'
import { useConnectionStore } from '@/stores/connectionStore'
import { useSignalR } from '@/composables/useSignalR'
import { useToast } from '@/composables/useToast'
import { useConfirm } from '@/composables/useConfirm'
import { transferApi } from '@/services/api'
import { isActiveTransfer } from '@/utils/transferStatus'
import { capacityRefusalMessage, errorMessage } from '@/utils/errors'
import { onCoverError } from '@/utils/coverPlaceholder'
import LoadingState from '@/components/common/LoadingState.vue'
import LoadError from '@/components/common/LoadError.vue'
import StatusBadge, { type StatusBadgeTone } from '@/components/common/StatusBadge.vue'
import { usePageTitle } from '@/router/pageTitle'
import { sharedIconText } from '@/utils/trackIcons'
import type { TransferProgressUpdate, TransferStatus } from '@/types'

const props = defineProps<{ itemId: string }>()

const libraryStore = useLibraryStore()
const connectionStore = useConnectionStore()
const { connect, joinTransfer, leaveTransfer, progressUpdates } = useSignalR()
const toast = useToast()
const { confirm } = useConfirm()

const overrideMinAge = ref<number | null>(null)
const overrideMaxAge = ref<number | null>(null)
const isTransferring = ref(false)
const activeTransferId = ref<string | null>(null)
const transferRefusal = ref<string | null>(null)

const book = computed(() => libraryStore.currentBookDetail)
const metadata = computed(() => book.value?.item?.media?.metadata)
usePageTitle(() => (book.value?.item.id === props.itemId ? metadata.value?.title : undefined))
const ageSuggestion = computed(() => book.value?.ageSuggestion)

const effectiveMinAge = computed(
  () => overrideMinAge.value ?? ageSuggestion.value?.suggestedMinAge ?? 5,
)
const effectiveMaxAge = computed(
  () => overrideMaxAge.value ?? ageSuggestion.value?.suggestedMaxAge ?? 10,
)
const isOverridden = computed(() => overrideMinAge.value !== null || overrideMaxAge.value !== null)

// The server refuses a range whose min is not below its max (AgeRange.IsMinBelowMax), as
// Settings already says before saving.
const isAgeRangeValid = computed(() => effectiveMinAge.value < effectiveMaxAge.value)

const TRANSFER_LABELS: Partial<Record<TransferStatus, string>> = {
  Pending: 'Transfer queued',
  Completed: 'On a Yoto card',
  Failed: 'Last transfer failed',
  Cancelled: 'Last transfer cancelled',
}

function transferLabel(status: TransferStatus): string {
  return TRANSFER_LABELS[status] ?? 'Transfer in progress'
}

function transferTone(status: TransferStatus): StatusBadgeTone {
  if (status === 'Completed') return 'success'
  if (status === 'Failed') return 'danger'
  if (status === 'Cancelled') return 'neutral'
  return status === 'Pending' ? 'warning' : 'info'
}

function yearsText(age: number): string {
  return age === 1 ? '1 year' : `${age} years`
}

function countText(n: number, noun: string): string {
  return `${n} ${noun}${n === 1 ? '' : 's'}`
}

const sharedIcon = computed(() => {
  const icons = book.value?.existingTransfer?.icons
  return icons ? sharedIconText(icons.tracksWithIcon, icons.distinctIcons) : null
})

const authorLine = computed(() => {
  const names = metadata.value?.authors?.map((a) => a.name).join(', ')
  return names ? `by ${names}` : 'Unknown author'
})

// The back link returns to the series page the person came from, or else to the Library. The web
// history keeps the previous path in its state, through a reload too; a direct load has none.
const router = useRouter()
const fromSeries = (() => {
  const back = router.options.history.state?.back
  if (typeof back !== 'string') return null
  const previous = router.resolve(back)
  return previous.name === 'series-detail' ? previous : null
})()

const backLink = computed<{ to: RouteLocationRaw; label: string }>(() => {
  if (!fromSeries) return { to: { name: 'library' }, label: 'Back to Library' }
  const seriesId = fromSeries.params.seriesId
  const name = metadata.value?.series?.find((s) => s.id === seriesId)?.name
  return { to: fromSeries.fullPath, label: name ? `Back to ${name}` : 'Back to series' }
})

// Live progress from SignalR
const liveProgress = computed<TransferProgressUpdate | null>(() => {
  if (!activeTransferId.value) return null
  return progressUpdates.value.get(activeTransferId.value) ?? null
})

// The transfer group this page joined. It is left when the transfer ends or the page closes, so
// the hub client does not keep rejoining it after every reconnect.
let watchedTransferId: string | null = null
let unmounted = false

async function watchTransfer(transferId: string) {
  if (watchedTransferId && watchedTransferId !== transferId) unwatchTransfer()
  watchedTransferId = transferId
  await connect()
  await joinTransfer(transferId)
  // The page may have closed while the join was on its way.
  if (unmounted) unwatchTransfer()
}

function unwatchTransfer() {
  const transferId = watchedTransferId
  watchedTransferId = null
  if (transferId) leaveTransfer(transferId).catch(() => {})
}

watch(liveProgress, (update) => {
  if (update && !isActiveTransfer(update.status)) unwatchTransfer()
})

onUnmounted(() => {
  unmounted = true
  unwatchTransfer()
})

async function loadBook() {
  await libraryStore.loadBookDetail(props.itemId)
}

onMounted(async () => {
  await loadBook()
  // If there's an active existing transfer, subscribe for updates
  if (
    book.value?.existingTransfer &&
    !['Completed', 'Failed', 'Cancelled'].includes(book.value.existingTransfer.status)
  ) {
    activeTransferId.value = book.value.existingTransfer.id
    await watchTransfer(book.value.existingTransfer.id)
  }
})

function formatDuration(seconds: number): string {
  const h = Math.floor(seconds / 3600)
  const m = Math.floor((seconds % 3600) / 60)
  return h > 0 ? `${h}h ${m}m` : `${m}m`
}

function resetAgeOverride() {
  overrideMinAge.value = null
  overrideMaxAge.value = null
}

async function startTransfer() {
  if (!connectionStore.userConnectionId || !isAgeRangeValid.value) return

  const ok = await confirm({
    title: 'Transfer to Yoto?',
    message: `This will create a Yoto MYO card for "${metadata.value?.title}". The audio will be downloaded, uploaded, and transcoded.`,
    confirmText: 'Start Transfer',
  })
  if (!ok) return
  await queueTransfer(false)
}

async function queueTransfer(allowOversized: boolean) {
  isTransferring.value = true
  transferRefusal.value = null

  try {
    const { data } = await transferApi.transferBook({
      absLibraryItemId: props.itemId,
      overrideMinAge: overrideMinAge.value ?? undefined,
      overrideMaxAge: overrideMaxAge.value ?? undefined,
      allowOversized: allowOversized || undefined,
    })
    toast.success('Transfer queued successfully!')

    // Subscribe to SignalR for live progress
    activeTransferId.value = data.transferId ?? null
    if (activeTransferId.value) await watchTransfer(activeTransferId.value)
  } catch (err: unknown) {
    // A capacity refusal says what to do instead (split it from the series page, or send it
    // anyway); a toast would disappear before that is read.
    const refusal = capacityRefusalMessage(err)
    if (refusal) transferRefusal.value = refusal
    else toast.error(`Transfer failed: ${errorMessage(err)}`)
  } finally {
    isTransferring.value = false
  }
}
</script>

<template>
  <div>
    <RouterLink
      :to="backLink.to"
      data-test="back-to-library"
      class="inline-flex items-center gap-1 min-h-11 mb-2 text-sm font-medium text-yoto-blue hover:underline focus-visible:outline-2 focus-visible:outline-yoto-blue rounded"
    >
      <span aria-hidden="true">&larr;</span> {{ backLink.label }}
    </RouterLink>

    <LoadingState v-if="libraryStore.isLoading" label="Loading book…" />

    <LoadError v-else-if="libraryStore.error" :message="libraryStore.error" @retry="loadBook" />

    <div v-else-if="book" class="space-y-6">
      <!-- Book header: the cover sits above the details on a phone, beside them from sm up. -->
      <div class="flex flex-col gap-6 sm:flex-row">
        <img
          :src="libraryStore.getCoverUrl(props.itemId)"
          alt=""
          data-test="book-cover"
          class="w-32 h-48 sm:w-48 sm:h-72 shrink-0 object-cover rounded-xl shadow-md bg-gray-100"
          @error="onCoverError"
        />
        <div class="flex-1 min-w-0 space-y-3">
          <h1 class="text-3xl font-bold text-gray-900 break-words">{{ metadata?.title }}</h1>
          <p v-if="metadata?.subtitle" class="text-lg text-gray-500">{{ metadata.subtitle }}</p>
          <p class="text-gray-600">{{ authorLine }}</p>
          <p v-if="metadata?.narrators?.length" class="text-sm text-gray-500">
            Narrated by {{ metadata.narrators.join(', ') }}
          </p>
          <div class="flex flex-wrap gap-2 mt-2">
            <span
              v-for="genre in metadata?.genres ?? []"
              :key="genre"
              class="px-2 py-1 bg-gray-100 text-gray-600 rounded-full text-xs"
            >
              {{ genre }}
            </span>
          </div>
          <div class="flex items-center space-x-4 text-sm text-gray-500 pt-2">
            <span>{{ formatDuration(book.item.media?.duration ?? 0) }}</span>
            <span>{{ countText(book.item.media?.numChapters ?? 0, 'chapter') }}</span>
            <span>{{ countText(book.item.media?.numAudioFiles ?? 0, 'file') }}</span>
          </div>
          <ul
            v-if="book.trackSplits.length"
            data-test="track-splits"
            class="text-sm text-gray-600 space-y-1"
          >
            <li v-for="split in book.trackSplits" :key="split.trackNumber">
              Track {{ split.trackNumber }} ({{ formatDuration(split.durationSeconds) }}) will be
              split into {{ split.parts }} parts to fit Yoto's per-track limit.
            </li>
          </ul>

          <!-- Series info -->
          <div v-if="metadata?.series?.length" class="flex flex-wrap items-center gap-2 pt-1">
            <RouterLink
              v-for="s in metadata.series"
              :key="s.id"
              :to="{
                name: 'series-detail',
                params: { seriesId: s.id },
                query: {
                  libraryId: book.item.libraryId ?? libraryStore.selectedLibraryId ?? undefined,
                },
              }"
              :data-test="`series-chip-${s.id}`"
              class="inline-flex items-center min-h-11 px-4 bg-yoto-blue/10 text-yoto-blue-dark rounded-full text-sm font-medium hover:bg-yoto-blue/20 focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-yoto-blue"
            >
              {{ s.name }} {{ s.sequence ? `#${s.sequence}` : '' }}
            </RouterLink>
          </div>

          <!-- Existing transfer badge -->
          <div v-if="book.existingTransfer" class="mt-2">
            <StatusBadge
              size="md"
              data-test="existing-transfer"
              :tone="transferTone(book.existingTransfer.status)"
            >
              {{ transferLabel(book.existingTransfer.status) }}
            </StatusBadge>
            <p v-if="sharedIcon" data-test="shared-icon" class="mt-1 text-sm text-gray-600">
              {{ sharedIcon }}
            </p>
          </div>
        </div>
      </div>

      <!-- Live progress and a capacity refusal sit under the header, so a transfer started from
           the sticky button shows near the top of the page. -->
      <div v-if="liveProgress" class="card">
        <div class="flex items-center justify-between mb-2">
          <h2 class="text-lg font-semibold">Transfer progress</h2>
          <StatusBadge data-test="live-status" :tone="transferTone(liveProgress.status)">
            {{ transferLabel(liveProgress.status) }}
          </StatusBadge>
        </div>
        <div
          role="progressbar"
          aria-label="Transfer progress"
          aria-valuemin="0"
          aria-valuemax="100"
          :aria-valuenow="liveProgress.progressPercent"
          class="w-full bg-gray-100 rounded-full h-2.5"
        >
          <div
            class="bg-yoto-blue h-2.5 rounded-full transition-all duration-300 motion-reduce:transition-none"
            :style="{ width: `${liveProgress.progressPercent}%` }"
          />
        </div>
        <p aria-live="polite" data-test="transfer-status" class="text-xs text-gray-500 mt-1">
          {{ liveProgress.currentStep ?? `${liveProgress.progressPercent}% complete` }}
        </p>
      </div>

      <div
        v-if="transferRefusal"
        role="alert"
        data-test="transfer-refusal"
        class="text-sm text-yoto-red bg-yoto-red/5 rounded-lg p-3 space-y-3"
      >
        <p data-test="transfer-refusal-message">{{ transferRefusal }}</p>
        <div class="flex flex-wrap items-center gap-3">
          <button
            type="button"
            data-test="send-anyway"
            class="btn-secondary"
            :disabled="isTransferring"
            @click="queueTransfer(true)"
          >
            Send anyway
          </button>
          <span class="text-xs text-yoto-red">
            Yoto may refuse a card this large, or it may not play to the end.
          </span>
        </div>
      </div>

      <!-- Description -->
      <div v-if="metadata?.description" class="card">
        <h2 class="text-lg font-semibold mb-2">Description</h2>
        <p class="text-sm text-gray-600 whitespace-pre-line leading-relaxed">
          {{ metadata.description }}
        </p>
      </div>

      <!-- Age range -->
      <div class="card">
        <h2 class="text-lg font-semibold mb-4">Age range</h2>

        <div v-if="ageSuggestion" class="space-y-4">
          <div class="flex flex-wrap items-center justify-between gap-2">
            <div>
              <p class="text-sm text-gray-600">
                <span class="font-medium">Suggested:</span> {{ ageSuggestion.suggestedMinAge }}–{{
                  ageSuggestion.suggestedMaxAge
                }}
                years
              </p>
              <p class="text-xs text-gray-500 mt-1">{{ ageSuggestion.reason }}</p>
            </div>
            <button
              v-if="isOverridden"
              type="button"
              data-test="reset-age"
              @click="resetAgeOverride"
              class="inline-flex items-center min-h-11 text-sm text-yoto-blue hover:underline focus-visible:outline-2 focus-visible:outline-yoto-blue rounded"
            >
              Reset to suggested
            </button>
          </div>

          <!-- Signals breakdown -->
          <div v-if="ageSuggestion.signals.length" class="flex flex-wrap gap-2">
            <span
              v-for="signal in ageSuggestion.signals"
              :key="`${signal.signal}-${signal.value}`"
              class="px-2 py-1 bg-gray-50 text-gray-500 rounded text-xs"
            >
              {{ signal.signal }}: {{ signal.value }} ({{ signal.weight }}%)
            </span>
          </div>

          <!-- Override sliders -->
          <div class="grid grid-cols-1 sm:grid-cols-2 gap-6 pt-2">
            <div>
              <label for="book-min-age" class="block text-sm font-medium text-gray-700 mb-1">
                Youngest age: {{ yearsText(effectiveMinAge) }}
              </label>
              <input
                id="book-min-age"
                data-test="min-age"
                type="range"
                min="0"
                max="18"
                :value="effectiveMinAge"
                :aria-valuetext="yearsText(effectiveMinAge)"
                :aria-invalid="!isAgeRangeValid"
                :aria-describedby="isAgeRangeValid ? undefined : 'book-age-error'"
                @input="overrideMinAge = Number(($event.target as HTMLInputElement).value)"
                class="w-full h-11 accent-yoto-blue"
              />
            </div>
            <div>
              <label for="book-max-age" class="block text-sm font-medium text-gray-700 mb-1">
                Oldest age: {{ yearsText(effectiveMaxAge) }}
              </label>
              <input
                id="book-max-age"
                data-test="max-age"
                type="range"
                min="0"
                max="18"
                :value="effectiveMaxAge"
                :aria-valuetext="yearsText(effectiveMaxAge)"
                :aria-invalid="!isAgeRangeValid"
                :aria-describedby="isAgeRangeValid ? undefined : 'book-age-error'"
                @input="overrideMaxAge = Number(($event.target as HTMLInputElement).value)"
                class="w-full h-11 accent-yoto-blue"
              />
            </div>
          </div>

          <p
            v-if="!isAgeRangeValid"
            id="book-age-error"
            data-test="age-error"
            role="alert"
            class="text-sm text-yoto-red"
          >
            The youngest age must be lower than the oldest age.
          </p>

          <p v-if="isOverridden" data-test="age-changed" class="text-xs text-gray-600">
            You changed this from the suggested {{ ageSuggestion.suggestedMinAge }}–{{
              ageSuggestion.suggestedMaxAge
            }}
            years.
          </p>
        </div>
      </div>

      <!-- Chapters -->
      <div class="card">
        <h2 class="text-lg font-semibold mb-4">
          Chapters ({{ book.item.media?.chapters?.length ?? 0 }})
        </h2>
        <div class="divide-y divide-gray-100">
          <div
            v-for="(chapter, i) in book.item.media?.chapters ?? []"
            :key="chapter.id"
            class="py-3 flex items-center justify-between"
          >
            <div class="flex items-center space-x-3">
              <span class="text-xs text-gray-500 w-6 text-right">{{ i + 1 }}</span>
              <span class="text-sm text-gray-800">{{ chapter.title }}</span>
            </div>
            <span class="text-xs text-gray-500">
              {{ formatDuration(chapter.end - chapter.start) }}
            </span>
          </div>
        </div>
      </div>

      <!-- Transfer button -->
      <div class="sticky bottom-4">
        <RouterLink
          v-if="!connectionStore.isYotoConnected"
          to="/setup"
          data-test="connect-yoto"
          class="btn-primary block w-full text-center text-lg py-3 shadow-lg"
        >
          Connect Yoto
        </RouterLink>
        <button
          v-else
          type="button"
          @click="startTransfer"
          :disabled="isTransferring || !!activeTransferId || !isAgeRangeValid"
          :aria-describedby="isAgeRangeValid ? undefined : 'book-age-error'"
          data-test="transfer-button"
          class="btn-primary w-full text-lg py-3 shadow-lg"
        >
          <template v-if="isTransferring">Queueing transfer…</template>
          <template v-else-if="activeTransferId">Transfer in progress…</template>
          <template v-else-if="book.existingTransfer?.status === 'Completed'">
            Transfer again
          </template>
          <template v-else>Transfer to Yoto card</template>
        </button>
      </div>
    </div>
  </div>
</template>
