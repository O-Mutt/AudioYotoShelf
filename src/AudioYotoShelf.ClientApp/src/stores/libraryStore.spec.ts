import { setActivePinia, createPinia } from 'pinia'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { libraryApi } from '@/services/api'
import { useConnectionStore } from '@/stores/connectionStore'
import { useLibraryStore } from '@/stores/libraryStore'

vi.mock('@/services/api', () => ({
  authApi: { getConnectionStatus: vi.fn(), logout: vi.fn(() => Promise.resolve({ data: {} })) },
  libraryApi: {
    getLibraries: vi.fn(),
    getLibraryItems: vi.fn(),
    getSeries: vi.fn(),
    getBookDetail: vi.fn(),
    getCoverUrl: vi.fn(),
  },
}))

describe('libraryStore', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    localStorage.clear()
    vi.clearAllMocks()
  })

  it('does not hit the API before a connection exists', async () => {
    const lib = useLibraryStore()

    await lib.loadLibraries()

    expect(libraryApi.getLibraries).not.toHaveBeenCalled()
  })

  it('loads libraries and selects the first when no default is set', async () => {
    useConnectionStore().setUserConnectionId('conn-1')
    vi.mocked(libraryApi.getLibraries).mockResolvedValue({
      data: [
        { id: 'lib-1', name: 'A', mediaType: 'book' },
        { id: 'lib-2', name: 'B', mediaType: 'book' },
      ],
    } as never)
    const lib = useLibraryStore()

    await lib.loadLibraries()

    expect(libraryApi.getLibraries).toHaveBeenCalledOnce()
    expect(lib.libraries).toHaveLength(2)
    expect(lib.selectedLibraryId).toBe('lib-1')
  })

  it('getCoverUrl returns empty string until connected, then delegates to the api', () => {
    const lib = useLibraryStore()
    expect(lib.getCoverUrl('item-1')).toBe('')

    useConnectionStore().setUserConnectionId('conn-1')
    vi.mocked(libraryApi.getCoverUrl).mockReturnValue('/api/libraries/items/item-1/cover')
    expect(lib.getCoverUrl('item-1')).toBe('/api/libraries/items/item-1/cover')
  })

  it('selectLibrary switches library and clears the search query', () => {
    const lib = useLibraryStore()

    lib.selectLibrary('lib-2')

    expect(lib.selectedLibraryId).toBe('lib-2')
    expect(lib.searchQuery).toBe('')
  })

  it('keeps the library already picked when the libraries load again', async () => {
    useConnectionStore().setUserConnectionId('conn-1')
    useConnectionStore().status = { defaultLibraryId: 'lib-1' } as never
    vi.mocked(libraryApi.getLibraries).mockResolvedValue({
      data: [
        { id: 'lib-1', name: 'A', mediaType: 'book' },
        { id: 'lib-2', name: 'B', mediaType: 'book' },
      ],
    } as never)
    const lib = useLibraryStore()
    lib.selectedLibraryId = 'lib-2'

    await lib.loadLibraries()

    expect(lib.selectedLibraryId).toBe('lib-2')
  })

  it.each([
    ['loadLibraries', 'getLibraries', 'Could not load your libraries: down'],
    ['loadItems', 'getLibraryItems', 'Could not load books: down'],
    ['loadSeries', 'getSeries', 'Could not load series: down'],
    ['loadBookDetail', 'getBookDetail', 'Could not load this book: down'],
  ] as const)('%s keeps a failure in error instead of throwing', async (load, api, message) => {
    useConnectionStore().setUserConnectionId('conn-1')
    vi.mocked(libraryApi[api]).mockRejectedValue(new Error('down'))
    const lib = useLibraryStore()
    lib.selectedLibraryId = 'lib-1'

    await expect(lib[load]('item-1' as never)).resolves.toBeUndefined()

    expect(lib.error).toBe(message)
    expect(lib.isLoading).toBe(false)
  })

  it('clears the error when the next load starts', async () => {
    useConnectionStore().setUserConnectionId('conn-1')
    vi.mocked(libraryApi.getLibraryItems).mockRejectedValueOnce(new Error('down'))
    vi.mocked(libraryApi.getLibraryItems).mockResolvedValueOnce({
      data: { results: [], total: 0, limit: 100, page: 0 },
    } as never)
    const lib = useLibraryStore()
    lib.selectedLibraryId = 'lib-1'

    await lib.loadItems()
    expect(lib.error).not.toBeNull()
    expect(lib.hasNoResults).toBe(false)

    await lib.loadItems()
    expect(lib.error).toBeNull()
    expect(lib.hasNoResults).toBe(true)
  })

  it('drops the previous book when a book fails to load', async () => {
    useConnectionStore().setUserConnectionId('conn-1')
    const lib = useLibraryStore()
    lib.currentBookDetail = { item: { id: 'old' } } as never
    vi.mocked(libraryApi.getBookDetail).mockRejectedValue(new Error('down'))

    await lib.loadBookDetail('new')

    expect(lib.currentBookDetail).toBeNull()
  })

  it('asks the API not to toast a failed series or book load, which the views show inline', async () => {
    useConnectionStore().setUserConnectionId('conn-1')
    vi.mocked(libraryApi.getSeries).mockResolvedValue({ data: { results: [], total: 0 } } as never)
    vi.mocked(libraryApi.getBookDetail).mockResolvedValue({ data: {} } as never)
    const lib = useLibraryStore()
    lib.selectedLibraryId = 'lib-1'

    await lib.loadSeries(2, 50)
    await lib.loadBookDetail('b1')

    expect(libraryApi.getSeries).toHaveBeenCalledWith('lib-1', 2, 50, { silentErrors: true })
    expect(libraryApi.getBookDetail).toHaveBeenCalledWith('b1', { silentErrors: true })
  })
})
