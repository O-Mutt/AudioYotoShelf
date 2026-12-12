import { defineStore } from 'pinia'
import { ref, computed, watch } from 'vue'
import { libraryApi } from '@/services/api'
import { useConnectionStore } from './connectionStore'
import { errorMessage } from '@/utils/errors'
import { readStorage, writeStorage } from '@/utils/safeStorage'
import type { AbsLibrary, AbsLibraryItem, AbsSeriesItem, BookDetailResponse } from '@/types'

export type SortField =
  'media.metadata.title' | 'media.metadata.authorName' | 'media.duration' | 'addedAt'

export type BookLayout = 'cards' | 'list'

export const SORT_OPTIONS: { label: string; value: SortField }[] = [
  { label: 'Title', value: 'media.metadata.title' },
  { label: 'Author', value: 'media.metadata.authorName' },
  { label: 'Duration', value: 'media.duration' },
  { label: 'Recently Added', value: 'addedAt' },
]

export const useLibraryStore = defineStore('library', () => {
  const connectionStore = useConnectionStore()

  // Core state
  const libraries = ref<AbsLibrary[]>([])
  const selectedLibraryId = ref<string | null>(null)
  const items = ref<AbsLibraryItem[]>([])
  const totalItems = ref(0)
  const currentPage = ref(0)
  const series = ref<AbsSeriesItem[]>([])
  const totalSeries = ref(0)
  const seriesPage = ref(0)
  const seriesPageSize = ref(100)
  const currentBookDetail = ref<BookDetailResponse | null>(null)
  const isLoading = ref(false)
  // Each load catches its own failure and keeps the reason here instead of throwing, so a view
  // shows it inline with a "Try again" and keeps its header and filters usable.
  const error = ref<string | null>(null)
  // The views show `error` inline, so a 5xx from these loads should not also toast.
  const SHOWS_OWN_ERROR = { silentErrors: true } as const

  // Persist the books/series toggle so it survives a refresh.
  const VIEW_MODE_KEY = 'ays:library:viewMode'
  const viewMode = ref<'books' | 'series'>(readViewMode())
  watch(viewMode, (mode) => writeStorage(VIEW_MODE_KEY, mode))

  // Persist the Books layout per browser, so the Library reopens the way the person left it.
  const BOOK_LAYOUT_KEY = 'ays:library:bookLayout'
  const bookLayout = ref<BookLayout>(readBookLayout())
  watch(bookLayout, (layout) => writeStorage(BOOK_LAYOUT_KEY, layout))

  // Search, sort & pagination state
  const searchQuery = ref('')
  const sortField = ref<SortField>('media.metadata.title')
  const sortDesc = ref(false)
  const pageSize = ref(100)

  const ucid = computed(() => connectionStore.userConnectionId)
  const pageCount = computed(() => Math.max(1, Math.ceil(totalItems.value / pageSize.value)))
  const pageCountSeries = computed(() =>
    Math.max(1, Math.ceil(totalSeries.value / seriesPageSize.value)),
  )
  const hasNoResults = computed(() => !isLoading.value && !error.value && items.value.length === 0)

  // --- Debounce helper ---
  let searchTimeout: ReturnType<typeof setTimeout> | null = null

  function debouncedSearch() {
    if (searchTimeout) clearTimeout(searchTimeout)
    searchTimeout = setTimeout(() => {
      currentPage.value = 0
      loadItems()
    }, 300)
  }

  function cancelSearchReload() {
    if (searchTimeout) clearTimeout(searchTimeout)
    searchTimeout = null
  }

  // Watch search query changes → debounced reload. Sync, so selectLibrary can cancel the reload
  // its own clear starts.
  watch(searchQuery, debouncedSearch, { flush: 'sync' })

  // Watch sort/page-size changes → immediate reload
  watch([sortField, sortDesc, pageSize], () => {
    currentPage.value = 0
    loadItems()
  })

  // Series page-size change → reload first series page
  watch(seriesPageSize, () => {
    if (viewMode.value === 'series') loadSeries(0)
  })

  // --- Actions ---

  async function loadLibraries() {
    if (!ucid.value) return
    isLoading.value = true
    error.value = null
    try {
      const { data } = await libraryApi.getLibraries(SHOWS_OWN_ERROR)
      libraries.value = data

      // Coming back from a detail page keeps the library the person picked.
      const has = (id: string | null | undefined): id is string =>
        !!id && data.some((l: AbsLibrary) => l.id === id)
      const defaultId = connectionStore.status?.defaultLibraryId
      if (!has(selectedLibraryId.value)) {
        selectedLibraryId.value = has(defaultId) ? defaultId : (data[0]?.id ?? null)
      }
    } catch (err: unknown) {
      error.value = `Could not load your libraries: ${errorMessage(err)}`
    } finally {
      isLoading.value = false
    }
  }

  async function loadItems(page = 0, limit = pageSize.value) {
    if (!ucid.value || !selectedLibraryId.value) return
    isLoading.value = true
    error.value = null
    try {
      const { data } = await libraryApi.getLibraryItems(
        selectedLibraryId.value,
        page,
        limit,
        false,
        searchQuery.value.trim() || undefined,
        sortField.value,
        sortDesc.value,
        SHOWS_OWN_ERROR,
      )
      items.value = data.results
      totalItems.value = data.total
      currentPage.value = page
    } catch (err: unknown) {
      error.value = `Could not load books: ${errorMessage(err)}`
    } finally {
      isLoading.value = false
    }
  }

  async function loadSeries(page = 0, limit = seriesPageSize.value) {
    if (!ucid.value || !selectedLibraryId.value) return
    isLoading.value = true
    error.value = null
    try {
      const { data } = await libraryApi.getSeries(
        selectedLibraryId.value,
        page,
        limit,
        SHOWS_OWN_ERROR,
      )
      series.value = data.results
      totalSeries.value = data.total
      seriesPage.value = page
    } catch (err: unknown) {
      error.value = `Could not load series: ${errorMessage(err)}`
    } finally {
      isLoading.value = false
    }
  }

  async function loadBookDetail(itemId: string) {
    if (!ucid.value) return
    isLoading.value = true
    error.value = null
    try {
      const { data } = await libraryApi.getBookDetail(itemId, SHOWS_OWN_ERROR)
      currentBookDetail.value = data
    } catch (err: unknown) {
      // Drop the previous book so its details are not shown under this book's address.
      currentBookDetail.value = null
      error.value = `Could not load this book: ${errorMessage(err)}`
    } finally {
      isLoading.value = false
    }
  }

  function getCoverUrl(itemId: string): string {
    if (!ucid.value) return ''
    return libraryApi.getCoverUrl(itemId)
  }

  function selectLibrary(libraryId: string) {
    selectedLibraryId.value = libraryId
    items.value = []
    series.value = []
    currentPage.value = 0
    seriesPage.value = 0
    searchQuery.value = ''
    // The selectedLibraryId watcher in LibraryView loads the new library; a search reload as well
    // would send a second request.
    cancelSearchReload()
  }

  function clearSearch() {
    searchQuery.value = ''
  }

  function readViewMode(): 'books' | 'series' {
    return readStorage(VIEW_MODE_KEY) === 'series' ? 'series' : 'books'
  }

  function readBookLayout(): BookLayout {
    return readStorage(BOOK_LAYOUT_KEY) === 'list' ? 'list' : 'cards'
  }

  return {
    // State
    libraries,
    selectedLibraryId,
    items,
    totalItems,
    currentPage,
    series,
    totalSeries,
    seriesPage,
    seriesPageSize,
    currentBookDetail,
    isLoading,
    error,
    viewMode,
    bookLayout,
    searchQuery,
    sortField,
    sortDesc,
    pageSize,
    // Computed
    pageCount,
    pageCountSeries,
    hasNoResults,
    // Actions
    loadLibraries,
    loadItems,
    loadSeries,
    loadBookDetail,
    getCoverUrl,
    selectLibrary,
    clearSearch,
  }
})
