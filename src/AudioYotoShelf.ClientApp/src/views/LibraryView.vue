<script setup lang="ts">
import { computed, nextTick, ref, onMounted, watch } from 'vue'
import { RouterLink } from 'vue-router'
import { useLibraryStore, SORT_OPTIONS } from '@/stores/libraryStore'
import { useSelection } from '@/composables/useSelection'
import { useToast } from '@/composables/useToast'
import { useConfirm } from '@/composables/useConfirm'
import { cardSetApi, transferApi } from '@/services/api'
import { matchesFilter, seriesCardBadges, type SeriesCardFilter } from '@/utils/seriesCardBadges'
import { onCoverError } from '@/utils/coverPlaceholder'
import LoadingState from '@/components/common/LoadingState.vue'
import LoadError from '@/components/common/LoadError.vue'
import StatusBadge, { toneFromColour } from '@/components/common/StatusBadge.vue'
import BookCard from '@/components/library/BookCard.vue'
import BookListRow from '@/components/library/BookListRow.vue'
import BookLayoutSwitch from '@/components/library/BookLayoutSwitch.vue'
import { formatDuration } from '@/components/library/bookMeta'
import type { CardLimits, SeriesCardStatus } from '@/types'

const libraryStore = useLibraryStore()
const toast = useToast()
const { confirm } = useConfirm()
const {
  isSelectionMode,
  selectionCount,
  hasSelection,
  toggleSelect,
  isSelected,
  selectAll,
  clearSelection,
  enterSelectionMode,
  getSelectedArray,
} = useSelection()

const isBatchTransferring = ref(false)

// Card-set badges for the series grid: one status call per page of series.
const cardStatus = ref<Map<string, SeriesCardStatus>>(new Map())
const cardLimits = ref<CardLimits | null>(null)
const seriesFilter = ref<SeriesCardFilter>('all')
const seriesFilters: { value: SeriesCardFilter; label: string }[] = [
  { value: 'all', label: 'All' },
  { value: 'not-on-cards', label: 'Not on cards' },
  { value: 'new-books', label: 'New books since last cards' },
]

const visibleSeries = computed(() =>
  libraryStore.series.filter((s) =>
    matchesFilter(seriesFilter.value, s, cardStatus.value.get(s.id)),
  ),
)

watch(
  () => libraryStore.series,
  async (series) => {
    if (series.length === 0) return
    try {
      const [{ data: statuses }, limits] = await Promise.all([
        cardSetApi.status(series.map((s) => s.id)),
        cardLimits.value ? Promise.resolve(null) : cardSetApi.limits(),
      ])
      cardStatus.value = new Map(statuses.map((st) => [st.absSeriesId, st]))
      if (limits) cardLimits.value = limits.data
    } catch {
      // Badges are a hint; the grid still works without them.
      cardStatus.value = new Map()
    }
  },
)

// Returns false when there is nothing more to load here: the libraries failed, there is no
// library, or loadLibraries picked a new one and the selectedLibraryId watcher loads it.
async function loadLibrariesFirst(): Promise<boolean> {
  const pickedBefore = libraryStore.selectedLibraryId
  await libraryStore.loadLibraries()
  if (libraryStore.error || !libraryStore.selectedLibraryId) return false
  return libraryStore.selectedLibraryId === pickedBefore
}

async function loadPage() {
  if (libraryStore.libraries.length === 0 && !(await loadLibrariesFirst())) return
  if (libraryStore.viewMode === 'series') await libraryStore.loadSeries(libraryStore.seriesPage)
  else await libraryStore.loadItems(libraryStore.currentPage)
}

onMounted(async () => {
  if (!(await loadLibrariesFirst())) return
  if (libraryStore.viewMode === 'series') await libraryStore.loadSeries()
  else await libraryStore.loadItems()
})

watch(
  () => libraryStore.selectedLibraryId,
  async (newId) => {
    if (newId) {
      clearSelection()
      if (libraryStore.viewMode === 'books') {
        await libraryStore.loadItems()
      } else {
        await libraryStore.loadSeries()
      }
    }
  },
)

watch(
  () => libraryStore.viewMode,
  async (mode) => {
    clearSelection()
    if (mode === 'books') await libraryStore.loadItems()
    else await libraryStore.loadSeries()
  },
)

function handleBookLongPress(itemId: string) {
  enterSelectionMode()
  toggleSelect(itemId)
}

function handleSelectAll() {
  selectAll(libraryStore.items.map((i) => i.id))
}

async function handleBatchTransfer() {
  const ids = getSelectedArray()
  if (ids.length === 0) return

  const ok = await confirm({
    title: `Transfer ${ids.length} book${ids.length > 1 ? 's' : ''} to Yoto?`,
    message: `This will create ${ids.length} Yoto MYO card${ids.length > 1 ? 's' : ''}. Each book will be queued as a separate transfer.`,
    confirmText: 'Transfer all',
    variant: 'primary',
  })
  if (!ok) return

  isBatchTransferring.value = true
  try {
    const { data } = await transferApi.transferBatch({
      absLibraryItemIds: ids,
    })
    toast.success(`Queued ${data.queued} transfer${data.queued > 1 ? 's' : ''}`)
    clearSelection()
  } catch {
    toast.error('Could not queue the transfers. Try again.')
  } finally {
    isBatchTransferring.value = false
  }
}

const results = ref<HTMLElement | null>(null)

// After Previous or Next the new page loads at the old scroll position, the pagination row at the
// bottom. Move to the top of the results once they are in, so the next Tab starts there.
async function goToPage(page: number) {
  if (libraryStore.viewMode === 'series') await libraryStore.loadSeries(page)
  else await libraryStore.loadItems(page)
  await nextTick()
  const el = results.value
  if (!el) return
  el.scrollIntoView?.({ block: 'start' })
  el.focus({ preventScroll: true })
}

function seriesLink(seriesId: string) {
  return {
    name: 'series-detail',
    params: { seriesId },
    query: { libraryId: libraryStore.selectedLibraryId ?? undefined },
  }
}

// The button names what pressing it does; its arrow shows the current order.
const sortDirectionAction = computed(() =>
  libraryStore.sortDesc ? 'Sort ascending' : 'Sort descending',
)

const CARD_FOCUS =
  'focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-yoto-blue'
</script>

<template>
  <div class="space-y-6">
    <!-- Header row -->
    <div class="flex items-center justify-between flex-wrap gap-3">
      <h1 class="text-2xl font-bold text-gray-900">Library</h1>

      <div class="flex flex-wrap items-center gap-3">
        <!-- A picker with one option is noise: show it only when there is a choice. -->
        <select
          v-if="libraryStore.libraries.length > 1"
          v-model="libraryStore.selectedLibraryId"
          aria-label="Library"
          @change="libraryStore.selectLibrary(($event.target as HTMLSelectElement).value)"
          class="input-field w-auto min-h-11"
        >
          <option v-for="lib in libraryStore.libraries" :key="lib.id" :value="lib.id">
            {{ lib.name }}
          </option>
        </select>

        <!-- View mode toggle -->
        <div class="flex bg-gray-100 rounded-lg p-1" role="group" aria-label="Show">
          <button
            type="button"
            :aria-pressed="libraryStore.viewMode === 'books'"
            @click="libraryStore.viewMode = 'books'"
            class="min-h-11 px-3 rounded-md text-sm font-medium transition-colors focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-yoto-blue"
            :class="
              libraryStore.viewMode === 'books'
                ? 'bg-white shadow-sm text-yoto-blue'
                : 'text-gray-500'
            "
          >
            Books
          </button>
          <button
            type="button"
            :aria-pressed="libraryStore.viewMode === 'series'"
            @click="libraryStore.viewMode = 'series'"
            class="min-h-11 px-3 rounded-md text-sm font-medium transition-colors focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-yoto-blue"
            :class="
              libraryStore.viewMode === 'series'
                ? 'bg-white shadow-sm text-yoto-blue'
                : 'text-gray-500'
            "
          >
            Series
          </button>
        </div>

        <BookLayoutSwitch v-if="libraryStore.viewMode === 'books'" />
      </div>
    </div>

    <!-- Search & Sort bar (books mode only) -->
    <div v-if="libraryStore.viewMode === 'books'" class="flex items-center gap-3 flex-wrap">
      <!-- Search input -->
      <div class="relative flex-1 min-w-[200px] max-w-md">
        <svg
          aria-hidden="true"
          class="absolute left-3 top-1/2 -translate-y-1/2 h-4 w-4 text-gray-500 pointer-events-none"
          xmlns="http://www.w3.org/2000/svg"
          fill="none"
          viewBox="0 0 24 24"
          stroke-width="2"
          stroke="currentColor"
        >
          <path
            stroke-linecap="round"
            stroke-linejoin="round"
            d="M21 21l-5.197-5.197m0 0A7.5 7.5 0 105.196 5.196a7.5 7.5 0 0010.607 10.607z"
          />
        </svg>
        <input
          v-model="libraryStore.searchQuery"
          type="search"
          aria-label="Search books"
          placeholder="Search by title or author…"
          class="input-field min-h-11 pl-10 pr-11 w-full placeholder:text-gray-500"
        />
        <button
          v-if="libraryStore.searchQuery"
          type="button"
          aria-label="Clear search"
          @click="libraryStore.clearSearch()"
          class="absolute right-0 top-1/2 -translate-y-1/2 flex items-center justify-center min-h-11 min-w-11 rounded-lg text-gray-500 hover:text-gray-700 transition-colors focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-yoto-blue"
        >
          <svg
            aria-hidden="true"
            xmlns="http://www.w3.org/2000/svg"
            class="h-4 w-4"
            viewBox="0 0 20 20"
            fill="currentColor"
          >
            <path
              fill-rule="evenodd"
              d="M10 18a8 8 0 100-16 8 8 0 000 16zM8.707 7.293a1 1 0 00-1.414 1.414L8.586 10l-1.293 1.293a1 1 0 101.414 1.414L10 11.414l1.293 1.293a1 1 0 001.414-1.414L11.414 10l1.293-1.293a1 1 0 00-1.414-1.414L10 8.586 8.707 7.293z"
              clip-rule="evenodd"
            />
          </svg>
        </button>
      </div>

      <!-- Sort dropdown + direction toggle -->
      <div class="flex items-center gap-2">
        <label for="library-sort" class="text-sm text-gray-500 whitespace-nowrap">Sort by</label>
        <select
          id="library-sort"
          v-model="libraryStore.sortField"
          class="input-field w-auto min-h-11 text-sm"
        >
          <option v-for="opt in SORT_OPTIONS" :key="opt.value" :value="opt.value">
            {{ opt.label }}
          </option>
        </select>
        <button
          type="button"
          data-testid="sort-direction"
          :aria-label="sortDirectionAction"
          :title="sortDirectionAction"
          @click="libraryStore.sortDesc = !libraryStore.sortDesc"
          class="flex items-center justify-center min-h-11 min-w-11 rounded-lg hover:bg-gray-100 transition-colors text-gray-500 focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-yoto-blue"
        >
          <svg
            v-if="!libraryStore.sortDesc"
            aria-hidden="true"
            xmlns="http://www.w3.org/2000/svg"
            class="h-4 w-4"
            viewBox="0 0 20 20"
            fill="currentColor"
          >
            <path
              fill-rule="evenodd"
              d="M3.293 9.707a1 1 0 010-1.414l6-6a1 1 0 011.414 0l6 6a1 1 0 01-1.414 1.414L11 5.414V17a1 1 0 11-2 0V5.414L4.707 9.707a1 1 0 01-1.414 0z"
              clip-rule="evenodd"
            />
          </svg>
          <svg
            v-else
            aria-hidden="true"
            xmlns="http://www.w3.org/2000/svg"
            class="h-4 w-4"
            viewBox="0 0 20 20"
            fill="currentColor"
          >
            <path
              fill-rule="evenodd"
              d="M16.707 10.293a1 1 0 010 1.414l-6 6a1 1 0 01-1.414 0l-6-6a1 1 0 111.414-1.414L9 14.586V3a1 1 0 012 0v11.586l4.293-4.293a1 1 0 011.414 0z"
              clip-rule="evenodd"
            />
          </svg>
        </button>
      </div>

      <!-- Selection mode toggle -->
      <button
        v-if="!isSelectionMode && libraryStore.items.length > 0"
        @click="enterSelectionMode()"
        class="btn-secondary text-sm"
        title="Select multiple books for batch transfer"
      >
        Select
      </button>

      <!-- Selection actions -->
      <div v-if="isSelectionMode" class="flex items-center gap-2">
        <button @click="handleSelectAll()" class="btn-secondary text-sm">Select all</button>
        <button @click="clearSelection()" class="btn-secondary text-sm">Cancel</button>
      </div>

      <!-- Results count -->
      <span
        v-if="!libraryStore.isLoading && !libraryStore.error"
        role="status"
        data-testid="result-count"
        class="text-sm text-gray-500 whitespace-nowrap ml-auto"
      >
        {{ libraryStore.totalItems }} book{{ libraryStore.totalItems !== 1 ? 's' : '' }}
        <span v-if="libraryStore.searchQuery">matching "{{ libraryStore.searchQuery }}"</span>
      </span>
    </div>

    <!-- Focused after a page change (goToPage); tabindex -1 keeps it out of the Tab order. -->
    <section
      ref="results"
      tabindex="-1"
      aria-label="Library results"
      data-testid="library-results"
      class="focus:outline-none"
    >
      <LoadingState v-if="libraryStore.isLoading" label="Loading library…" />

      <LoadError v-else-if="libraryStore.error" :message="libraryStore.error" @retry="loadPage" />

      <!-- Empty state: No books -->
      <div
        v-else-if="libraryStore.viewMode === 'books' && libraryStore.hasNoResults"
        class="text-center py-16"
      >
        <svg
          aria-hidden="true"
          xmlns="http://www.w3.org/2000/svg"
          class="mx-auto h-16 w-16 text-gray-300"
          fill="none"
          viewBox="0 0 24 24"
          stroke-width="1"
          stroke="currentColor"
        >
          <path
            stroke-linecap="round"
            stroke-linejoin="round"
            d="M12 6.042A8.967 8.967 0 006 3.75c-1.052 0-2.062.18-3 .512v14.25A8.987 8.987 0 016 18c2.305 0 4.408.867 6 2.292m0-14.25a8.966 8.966 0 016-2.292c1.052 0 2.062.18 3 .512v14.25A8.987 8.987 0 0018 18a8.967 8.967 0 00-6 2.292m0-14.25v14.25"
          />
        </svg>
        <h2 class="mt-4 text-lg font-medium text-gray-700">
          {{ libraryStore.searchQuery ? 'No books match your search' : 'No books in this library' }}
        </h2>
        <p class="mt-2 text-sm text-gray-500">
          {{
            libraryStore.searchQuery
              ? 'Try a different search term or clear the filter.'
              : 'Add some audiobooks to Audiobookshelf to get started.'
          }}
        </p>
        <button
          v-if="libraryStore.searchQuery"
          @click="libraryStore.clearSearch()"
          class="mt-4 btn-secondary text-sm"
        >
          Clear search
        </button>
      </div>

      <!-- Books: cards -->
      <div
        v-else-if="libraryStore.viewMode === 'books' && libraryStore.bookLayout === 'cards'"
        class="grid grid-cols-2 sm:grid-cols-3 md:grid-cols-4 lg:grid-cols-5 xl:grid-cols-6 gap-4"
      >
        <BookCard
          v-for="item in libraryStore.items"
          :key="item.id"
          :item="item"
          :cover-url="libraryStore.getCoverUrl(item.id)"
          :selection-mode="isSelectionMode"
          :selected="isSelected(item.id)"
          @toggle="toggleSelect"
          @select-start="handleBookLongPress"
        />
      </div>

      <!-- Books: list -->
      <ul
        v-else-if="libraryStore.viewMode === 'books'"
        role="list"
        aria-label="Books"
        class="card p-0 overflow-hidden divide-y divide-gray-100"
      >
        <li v-for="item in libraryStore.items" :key="item.id">
          <BookListRow
            :item="item"
            :cover-url="libraryStore.getCoverUrl(item.id)"
            :selection-mode="isSelectionMode"
            :selected="isSelected(item.id)"
            @toggle="toggleSelect"
            @select-start="handleBookLongPress"
          />
        </li>
      </ul>

      <!-- Empty state: No series -->
      <div
        v-else-if="
          libraryStore.viewMode === 'series' &&
          libraryStore.series.length === 0 &&
          !libraryStore.isLoading
        "
        class="text-center py-16"
      >
        <svg
          aria-hidden="true"
          xmlns="http://www.w3.org/2000/svg"
          class="mx-auto h-16 w-16 text-gray-300"
          fill="none"
          viewBox="0 0 24 24"
          stroke-width="1"
          stroke="currentColor"
        >
          <path
            stroke-linecap="round"
            stroke-linejoin="round"
            d="M3.75 12h16.5m-16.5 3.75h16.5M3.75 19.5h16.5M5.625 4.5h12.75a1.875 1.875 0 010 3.75H5.625a1.875 1.875 0 010-3.75z"
          />
        </svg>
        <h2 class="mt-4 text-lg font-medium text-gray-700">No series found</h2>
        <p class="mt-2 text-sm text-gray-500">
          Series are detected from your audiobook metadata in Audiobookshelf.
        </p>
      </div>

      <!-- Series Grid -->
      <div
        v-else-if="libraryStore.viewMode === 'series'"
        class="grid grid-cols-2 sm:grid-cols-3 md:grid-cols-4 lg:grid-cols-5 gap-4"
      >
        <div class="col-span-full flex flex-wrap gap-2" role="group" aria-label="Filter series">
          <button
            v-for="f in seriesFilters"
            :key="f.value"
            type="button"
            class="min-h-11 px-4 rounded-full text-sm border focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-yoto-blue"
            :class="
              seriesFilter === f.value
                ? 'bg-yoto-blue text-white border-yoto-blue'
                : 'border-gray-200 text-gray-600 hover:bg-gray-50'
            "
            :aria-pressed="seriesFilter === f.value"
            :data-testid="`series-filter-${f.value}`"
            @click="seriesFilter = f.value"
          >
            {{ f.label }}
          </button>
        </div>
        <div
          v-if="visibleSeries.length === 0"
          data-testid="series-filter-empty"
          class="col-span-full text-center py-12"
        >
          <p class="text-sm text-gray-500">No series on this page match this filter.</p>
          <button type="button" class="mt-4 btn-secondary text-sm" @click="seriesFilter = 'all'">
            Show all series
          </button>
        </div>
        <RouterLink
          v-for="s in visibleSeries"
          :key="s.id"
          :to="seriesLink(s.id)"
          :data-testid="`series-card-${s.id}`"
          class="card block cursor-pointer hover:shadow-md hover:-translate-y-0.5 motion-reduce:transform-none motion-reduce:transition-none transition-all p-0 overflow-hidden"
          :class="CARD_FOCUS"
        >
          <!-- Fanned covers -->
          <div class="aspect-[3/2] bg-gray-100 flex items-center justify-center px-4">
            <div class="flex -space-x-6">
              <img
                v-for="(book, i) in s.books.slice(0, 3)"
                :key="book.id"
                :src="libraryStore.getCoverUrl(book.id)"
                alt=""
                class="w-16 h-24 object-cover rounded-md border-2 border-white shadow-sm"
                :style="{ zIndex: 3 - i }"
                loading="lazy"
                @error="onCoverError"
              />
            </div>
          </div>
          <div class="p-3">
            <h2 class="font-semibold text-sm text-gray-900 line-clamp-2">{{ s.name }}</h2>
            <p class="text-xs text-gray-500 mt-1">
              {{ s.books.length }} book{{ s.books.length !== 1 ? 's' : '' }} ·
              {{ formatDuration(s.totalDuration) }}
            </p>
            <div class="flex flex-wrap gap-1 mt-2" :data-testid="`series-badges-${s.id}`">
              <StatusBadge
                v-for="badge in seriesCardBadges(s, cardStatus.get(s.id), cardLimits)"
                :key="badge.label"
                :tone="toneFromColour(badge.tone)"
              >
                {{ badge.label }}
              </StatusBadge>
            </div>
          </div>
        </RouterLink>
      </div>
    </section>

    <!-- Pagination -->
    <div
      v-if="
        !libraryStore.isLoading &&
        !libraryStore.error &&
        libraryStore.viewMode === 'books' &&
        libraryStore.totalItems > libraryStore.pageSize
      "
      data-testid="pagination"
      class="flex flex-wrap justify-center items-center gap-2 pt-4"
    >
      <button
        @click="goToPage(libraryStore.currentPage - 1)"
        :disabled="libraryStore.currentPage === 0"
        class="btn-secondary text-sm"
      >
        Previous
      </button>
      <span class="px-2 text-sm text-gray-500 whitespace-nowrap">
        Page {{ libraryStore.currentPage + 1 }} of {{ libraryStore.pageCount }}
      </span>
      <button
        @click="goToPage(libraryStore.currentPage + 1)"
        :disabled="
          (libraryStore.currentPage + 1) * libraryStore.pageSize >= libraryStore.totalItems
        "
        class="btn-secondary text-sm"
      >
        Next
      </button>
      <select
        v-model.number="libraryStore.pageSize"
        aria-label="Books per page"
        class="input-field w-auto min-h-11 text-sm"
      >
        <option :value="25">25 / page</option>
        <option :value="50">50 / page</option>
        <option :value="100">100 / page</option>
        <option :value="200">200 / page</option>
      </select>
    </div>

    <!-- Series Pagination -->
    <div
      v-if="
        !libraryStore.isLoading &&
        !libraryStore.error &&
        libraryStore.viewMode === 'series' &&
        libraryStore.totalSeries > libraryStore.seriesPageSize
      "
      data-testid="pagination"
      class="flex flex-wrap justify-center items-center gap-2 pt-4"
    >
      <button
        @click="goToPage(libraryStore.seriesPage - 1)"
        :disabled="libraryStore.seriesPage === 0"
        class="btn-secondary text-sm"
      >
        Previous
      </button>
      <span class="px-2 text-sm text-gray-500 whitespace-nowrap">
        Page {{ libraryStore.seriesPage + 1 }} of {{ libraryStore.pageCountSeries }}
      </span>
      <button
        @click="goToPage(libraryStore.seriesPage + 1)"
        :disabled="
          (libraryStore.seriesPage + 1) * libraryStore.seriesPageSize >= libraryStore.totalSeries
        "
        class="btn-secondary text-sm"
      >
        Next
      </button>
      <select
        v-model.number="libraryStore.seriesPageSize"
        aria-label="Series per page"
        class="input-field w-auto min-h-11 text-sm"
      >
        <option :value="25">25 / page</option>
        <option :value="50">50 / page</option>
        <option :value="100">100 / page</option>
        <option :value="200">200 / page</option>
      </select>
    </div>

    <!-- Floating batch action bar (Phase 2) -->
    <Transition
      enter-active-class="transition-all duration-200 ease-out motion-reduce:transition-none"
      leave-active-class="transition-all duration-150 ease-in motion-reduce:transition-none"
      enter-from-class="translate-y-full opacity-0"
      leave-to-class="translate-y-full opacity-0"
    >
      <!--
        Below sm the bar spans the screen and the button reads "Transfer N"; its aria-label keeps
        the full "Transfer N to Yoto". Centred with left-1/2, the bar could only use half the
        screen, which wrapped the label over three lines on a phone.
      -->
      <div
        v-if="hasSelection"
        data-testid="batch-bar"
        class="fixed inset-x-4 bottom-4 sm:inset-x-auto sm:bottom-6 sm:left-1/2 sm:-translate-x-1/2 bg-white rounded-xl shadow-xl border border-gray-200 px-4 sm:px-6 py-2 flex items-center justify-between gap-3 sm:gap-4 z-40"
      >
        <span class="text-sm font-medium text-gray-700 whitespace-nowrap">
          {{ selectionCount }} selected
        </span>
        <div class="flex items-center gap-1 sm:gap-4">
          <button
            type="button"
            :aria-label="isBatchTransferring ? undefined : `Transfer ${selectionCount} to Yoto`"
            :disabled="isBatchTransferring"
            class="btn-primary text-sm min-h-11 whitespace-nowrap"
            @click="handleBatchTransfer"
          >
            <template v-if="isBatchTransferring">Queuing…</template>
            <template v-else>
              <!-- btn-primary is a flex box, so the span is a flex item and a plain leading space in it is trimmed; &nbsp; is not. -->
              Transfer {{ selectionCount }}<span class="hidden sm:inline">&nbsp;to Yoto</span>
            </template>
          </button>
          <button
            type="button"
            class="min-h-11 px-3 text-sm text-gray-500 hover:text-gray-700 rounded-md focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-yoto-blue"
            @click="clearSelection()"
          >
            Cancel
          </button>
        </div>
      </div>
    </Transition>
  </div>
</template>
