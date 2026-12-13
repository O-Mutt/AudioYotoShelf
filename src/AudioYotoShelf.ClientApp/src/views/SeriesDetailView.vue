<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { useLibraryStore } from '@/stores/libraryStore'
import { useConnectionStore } from '@/stores/connectionStore'
import { libraryApi, transferApi } from '@/services/api'
import { onCoverError } from '@/utils/coverPlaceholder'
import { errorMessage, statusCode } from '@/utils/errors'
import LoadingState from '@/components/common/LoadingState.vue'
import LoadError from '@/components/common/LoadError.vue'
import { usePageTitle } from '@/router/pageTitle'
import CardPlanPanel, { type SeriesBookOption } from '@/components/cardsets/CardPlanPanel.vue'
import type { AbsSeriesItem } from '@/types'

const props = defineProps<{ seriesId: string; libraryId?: string }>()
const libraryStore = useLibraryStore()
const connectionStore = useConnectionStore()

const seriesDetail = ref<AbsSeriesItem | null>(null)
usePageTitle(() => seriesDetail.value?.name)
const isLoading = ref(true)
const loadError = ref<string | null>(null)
const isNotFound = ref(false)
const isTransferring = ref(false)
const transferMessage = ref<string | null>(null)
const isTransferError = ref(false)

const resolvedLibraryId = computed(() => props.libraryId ?? libraryStore.selectedLibraryId ?? null)
const seriesBooks = computed<SeriesBookOption[]>(() =>
  (seriesDetail.value?.books ?? []).map((b) => ({
    id: b.id,
    title: b.media?.metadata?.title ?? 'Unknown',
    sequence: b.sequence ?? null,
  })),
)

async function loadSeries() {
  isLoading.value = true
  loadError.value = null
  isNotFound.value = false
  try {
    if (!connectionStore.userConnectionId) {
      loadError.value = 'Connect to Audiobookshelf to see this series.'
      return
    }
    const { data } = await libraryApi.getSeriesDetail(
      props.seriesId,
      props.libraryId ?? libraryStore.selectedLibraryId ?? undefined,
      // The page shows a failed load inline, so a 5xx should not also toast.
      { silentErrors: true },
    )
    seriesDetail.value = (data as AbsSeriesItem | null) ?? null
    isNotFound.value = !seriesDetail.value
  } catch (err: unknown) {
    if (statusCode(err) === 404) isNotFound.value = true
    else loadError.value = `Could not load this series: ${errorMessage(err)}`
  } finally {
    isLoading.value = false
  }
}

onMounted(loadSeries)

function formatDuration(seconds: number): string {
  const h = Math.floor(seconds / 3600)
  const m = Math.floor((seconds % 3600) / 60)
  return h > 0 ? `${h}h ${m}m` : `${m}m`
}

const bookCountLabel = computed(() => {
  const n = seriesDetail.value?.books.length ?? 0
  return `${n} book${n !== 1 ? 's' : ''}`
})

async function transferSeries() {
  const libraryId = props.libraryId ?? libraryStore.selectedLibraryId
  if (!connectionStore.userConnectionId || !libraryId) return
  isTransferring.value = true
  transferMessage.value = null
  isTransferError.value = false
  try {
    const { data } = await transferApi.transferSeries({
      absSeriesId: props.seriesId,
      absLibraryId: libraryId,
    })
    transferMessage.value = data?.message ?? 'Series transfer queued.'
  } catch (err: unknown) {
    transferMessage.value = `Could not queue the series: ${errorMessage(err)}`
    isTransferError.value = true
  } finally {
    isTransferring.value = false
  }
}
</script>

<template>
  <div>
    <RouterLink
      :to="{ name: 'library' }"
      data-test="back-to-library"
      class="inline-flex items-center gap-1 min-h-11 mb-2 text-sm font-medium text-yoto-blue hover:underline"
    >
      <span aria-hidden="true">&larr;</span> Back to Library
    </RouterLink>

    <LoadingState v-if="isLoading" label="Loading series…" />

    <div v-else-if="isNotFound" data-test="series-not-found" class="text-center py-12">
      <h1 class="text-lg font-medium text-gray-700">Series not found</h1>
      <p class="mt-2 text-sm text-gray-500">
        It may have been removed or renamed in Audiobookshelf.
      </p>
      <RouterLink :to="{ name: 'library' }" class="mt-4 inline-block btn-secondary text-sm">
        Go to Library
      </RouterLink>
    </div>

    <LoadError v-else-if="loadError" :message="loadError" @retry="loadSeries" />

    <div v-else-if="seriesDetail" class="space-y-6">
      <div>
        <h1 class="text-3xl font-bold text-gray-900">{{ seriesDetail.name }}</h1>
        <p class="text-gray-500 mt-1">
          {{ bookCountLabel }} · {{ formatDuration(seriesDetail.totalDuration) }}
        </p>
        <p
          v-if="seriesDetail.description"
          data-test="series-description"
          class="text-gray-600 text-sm mt-3"
        >
          {{ seriesDetail.description }}
        </p>
      </div>

      <CardPlanPanel
        v-if="resolvedLibraryId"
        :series-id="seriesId"
        :library-id="resolvedLibraryId"
        :series-books="seriesBooks"
      >
        <template #secondary-actions>
          <button
            type="button"
            @click="transferSeries"
            :disabled="isTransferring || !connectionStore.isYotoConnected"
            :aria-describedby="connectionStore.isYotoConnected ? undefined : 'series-yoto-hint'"
            class="btn-secondary"
            title="Send each book to a card of its own"
          >
            {{ isTransferring ? 'Queueing…' : 'One card per book' }}
          </button>
          <p
            v-if="!connectionStore.isYotoConnected"
            id="series-yoto-hint"
            data-test="yoto-hint"
            class="basis-full text-sm text-gray-600"
          >
            <RouterLink
              to="/settings"
              class="inline-flex items-center min-h-11 font-medium text-yoto-blue hover:underline focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-yoto-blue"
              >Connect Yoto in Settings</RouterLink
            >
            to send books.
          </p>
        </template>
      </CardPlanPanel>

      <p
        v-if="transferMessage"
        data-test="transfer-message"
        :role="isTransferError ? 'alert' : 'status'"
        class="text-sm"
        :class="isTransferError ? 'text-yoto-red' : 'text-green-700'"
      >
        {{ transferMessage }}
      </p>

      <!-- Books in series -->
      <div class="space-y-3">
        <RouterLink
          v-for="book in seriesDetail.books"
          :key="book.id"
          :to="{ name: 'book-detail', params: { itemId: book.id } }"
          :data-testid="`series-book-${book.id}`"
          class="card cursor-pointer hover:shadow-md transition-shadow flex items-center space-x-4 p-4 focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-yoto-blue"
        >
          <img
            :src="libraryStore.getCoverUrl(book.id)"
            alt=""
            class="w-14 h-20 object-cover rounded-lg bg-gray-100"
            loading="lazy"
            @error="onCoverError"
          />
          <div class="flex-1 min-w-0">
            <div class="flex items-center space-x-2">
              <span
                v-if="book.sequence"
                class="px-2 py-0.5 bg-yoto-blue/10 text-yoto-blue-dark text-xs font-bold rounded-full"
              >
                #{{ book.sequence }}
              </span>
              <h3 class="font-medium text-gray-900 truncate">
                {{ book.media?.metadata?.title ?? 'Unknown title' }}
              </h3>
            </div>
            <p class="text-sm text-gray-500 mt-1">
              {{ book.media?.metadata?.authors?.map((a) => a.name).join(', ') }}
            </p>
            <p v-if="book.media" class="text-xs text-gray-500 mt-1">
              {{ formatDuration(book.media.duration) }} · {{ book.media.numChapters }} chapter{{
                book.media.numChapters === 1 ? '' : 's'
              }}
            </p>
          </div>
          <svg
            aria-hidden="true"
            class="w-5 h-5 text-gray-300 flex-shrink-0"
            fill="none"
            stroke="currentColor"
            viewBox="0 0 24 24"
          >
            <path
              stroke-linecap="round"
              stroke-linejoin="round"
              stroke-width="2"
              d="M9 5l7 7-7 7"
            />
          </svg>
        </RouterLink>
      </div>
    </div>
  </div>
</template>
