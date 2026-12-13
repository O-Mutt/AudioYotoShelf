import { flushPromises, mount } from '@vue/test-utils'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { adminApi } from '@/services/api'
import AdminView from '@/views/AdminView.vue'
import type { AdminOverview, AdminUser, UsagePoint } from '@/types'

vi.mock('@/services/api', () => ({
  adminApi: {
    getOverview: vi.fn(),
    getUsers: vi.fn(),
    getUsage: vi.fn(),
  },
}))

const { toastError } = vi.hoisted(() => ({ toastError: vi.fn() }))
vi.mock('@/composables/useToast', () => ({
  useToast: () => ({ error: toastError, success: vi.fn(), info: vi.fn() }),
}))

function overview(overrides: Partial<AdminOverview> = {}): AdminOverview {
  return {
    totalUsers: 7,
    absConnectedUsers: 5,
    yotoConnectedUsers: 3,
    adminUsers: 1,
    activeUsers7d: 4,
    activeUsers30d: 6,
    totalLogins: 42,
    logins7d: 9,
    logins30d: 20,
    totalTransfers: 15,
    completedTransfers: 12,
    failedTransfers: 3,
    transferSuccessRate: 80,
    transfers7d: 5,
    totalPlaylists: 2,
    ...overrides,
  }
}

function user(overrides: Partial<AdminUser> = {}): AdminUser {
  return {
    id: 'u1',
    username: 'alice',
    isAdmin: false,
    absConnected: true,
    yotoConnected: false,
    createdAt: '2026-01-01T00:00:00Z',
    lastLoginAt: null,
    loginCount: 3,
    transferCount: 2,
    ...overrides,
  }
}

function days(points: Array<[number, number]>): UsagePoint[] {
  return points.map(([logins, transfers], i) => ({
    date: `2026-12-${String(i + 1).padStart(2, '0')}`,
    logins,
    transfers,
  }))
}

function mockApi({
  o = overview(),
  u = [] as AdminUser[],
  g = [] as UsagePoint[],
}: { o?: AdminOverview; u?: AdminUser[]; g?: UsagePoint[] } = {}) {
  vi.mocked(adminApi.getOverview).mockResolvedValue({ data: o } as never)
  vi.mocked(adminApi.getUsers).mockResolvedValue({ data: u } as never)
  vi.mocked(adminApi.getUsage).mockResolvedValue({ data: g } as never)
}

describe('AdminView', () => {
  beforeEach(() => vi.clearAllMocks())

  it('shows one loading status until the first load settles', async () => {
    mockApi()
    const wrapper = mount(AdminView)

    expect(wrapper.find('[role="status"]').text()).toContain('Loading usage…')
    expect(wrapper.html()).not.toContain('...')

    await flushPromises()
    expect(wrapper.find('[role="status"]').exists()).toBe(false)
  })

  it('renders each overview metric as a term and its value', async () => {
    mockApi()
    const wrapper = mount(AdminView)
    await flushPromises()

    const pairs = wrapper
      .findAll('dl > div')
      .map((tile) => [tile.find('dt').text(), tile.find('dd').text()])
    expect(pairs).toContainEqual(['Total users', '7'])
    expect(pairs).toContainEqual(['Transfer success', '80%'])
    expect(wrapper.text()).toContain('No users yet.')
  })

  it('keeps the users table when the usage request fails, and Try again reloads only usage', async () => {
    mockApi({ u: [user()] })
    vi.mocked(adminApi.getUsage).mockRejectedValueOnce(new Error('boom'))

    const wrapper = mount(AdminView)
    await flushPromises()

    const usage = wrapper.find('[data-test="usage"]')
    expect(usage.find('[data-test="load-error"]').text()).toContain(
      'Could not load the last 14 days.',
    )
    expect(wrapper.find('[data-test="users"] table').text()).toContain('alice')
    expect(wrapper.text()).toContain('Total users')

    vi.mocked(adminApi.getUsage).mockResolvedValueOnce({ data: days([[2, 1]]) } as never)
    await usage.find('[data-test="retry"]').trigger('click')
    await flushPromises()

    expect(adminApi.getUsage).toHaveBeenCalledTimes(2)
    expect(adminApi.getOverview).toHaveBeenCalledTimes(1)
    expect(adminApi.getUsers).toHaveBeenCalledTimes(1)
    expect(wrapper.find('[data-test="load-error"]').exists()).toBe(false)
    expect(wrapper.find('[data-test="usage-chart"]').exists()).toBe(true)
  })

  // App.vue's axios handler toasts every 5xx unless the request carries silentErrors (App.spec.ts
  // covers that). Each part already shows an inline error, so a toast would say it twice.
  it('a failed admin request raises no toast', async () => {
    const serverError = Object.assign(new Error('Request failed with status code 500'), {
      response: { status: 500 },
    })
    vi.mocked(adminApi.getOverview).mockRejectedValue(serverError)
    vi.mocked(adminApi.getUsers).mockRejectedValue(serverError)
    vi.mocked(adminApi.getUsage).mockRejectedValue(serverError)

    const wrapper = mount(AdminView)
    await flushPromises()
    await wrapper.find('[data-test="usage"] [data-test="retry"]').trigger('click')
    await flushPromises()

    const silent = { silentErrors: true }
    expect(adminApi.getOverview).toHaveBeenCalledWith(silent)
    expect(adminApi.getUsers).toHaveBeenCalledWith(silent)
    expect(vi.mocked(adminApi.getUsage).mock.calls).toEqual([
      [14, silent],
      [14, silent],
    ])
    expect(toastError).not.toHaveBeenCalled()
    expect(wrapper.findAll('[data-test="load-error"]')).toHaveLength(3)
  })

  it('shows an error per failed part and never a blank page', async () => {
    vi.mocked(adminApi.getOverview).mockRejectedValue(new Error('boom'))
    vi.mocked(adminApi.getUsers).mockRejectedValue(new Error('boom'))
    vi.mocked(adminApi.getUsage).mockRejectedValue(new Error('boom'))

    const wrapper = mount(AdminView)
    await flushPromises()

    const errors = wrapper.findAll('[data-test="load-error"]')
    expect(errors.map((e) => e.text())).toEqual([
      expect.stringContaining('Could not load the usage totals.'),
      expect.stringContaining('Could not load the last 14 days.'),
      expect.stringContaining('Could not load the users.'),
    ])
    expect(errors.every((e) => e.attributes('role') === 'alert')).toBe(true)
  })

  it('reloads the overview on Try again', async () => {
    mockApi()
    vi.mocked(adminApi.getOverview).mockRejectedValueOnce(new Error('boom'))

    const wrapper = mount(AdminView)
    await flushPromises()
    expect(wrapper.text()).not.toContain('Total users')

    await wrapper.find('[data-test="overview"] [data-test="retry"]').trigger('click')
    await flushPromises()

    expect(adminApi.getOverview).toHaveBeenCalledTimes(2)
    expect(wrapper.text()).toContain('Total users')
  })

  it('shows an empty state instead of the chart when every day is zero', async () => {
    mockApi({
      g: days([
        [0, 0],
        [0, 0],
        [0, 0],
      ]),
    })
    const wrapper = mount(AdminView)
    await flushPromises()

    expect(wrapper.find('[data-test="usage-empty"]').text()).toBe(
      'No logins or transfers in the last 14 days.',
    )
    expect(wrapper.find('[data-test="usage-chart"]').exists()).toBe(false)
    expect(wrapper.find('[data-test="usage-table"]').exists()).toBe(false)
  })

  it('sums the chart up in its label and lists each day in a hidden table', async () => {
    mockApi({
      g: days([
        [10, 3],
        [21, 5],
        [0, 1],
      ]),
    })
    const wrapper = mount(AdminView)
    await flushPromises()

    const chart = wrapper.find('[data-test="usage-chart"]')
    expect(chart.attributes('role')).toBe('img')
    expect(chart.attributes('aria-label')).toBe('Last 14 days: 31 logins, 9 transfers')

    const table = wrapper.find('[data-test="usage-table"]')
    expect(table.classes()).toContain('sr-only')
    const rows = table.findAll('tbody tr')
    expect(rows).toHaveLength(3)
    expect(rows[1].findAll('td').map((c) => c.text())).toEqual(['21', '5'])
  })

  // yoto-green is about 2:1 on white; a chart bar needs 3:1 to stand out from the card.
  it('draws the Transfers bars and legend swatch in yoto-green-dark', async () => {
    mockApi({ g: days([[1, 2]]) })
    const wrapper = mount(AdminView)
    await flushPromises()

    const marks = [
      wrapper.find('[data-test="transfers-bar"]'),
      wrapper.find('[data-test="transfers-swatch"]'),
    ]
    for (const mark of marks) {
      expect(mark.classes()).toContain('bg-yoto-green-dark')
      expect(mark.classes()).not.toContain('bg-yoto-green')
    }
  })

  it('names each bar tooltip with the long day, as the hidden table does', async () => {
    mockApi({ g: days([[2, 1]]) })
    const wrapper = mount(AdminView)
    await flushPromises()

    const day = wrapper.find('[data-test="usage-table"] tbody th').text()
    const title = wrapper.find('[data-test="usage-chart"] [title]').attributes('title')
    expect(title).toBe(`${day}: 2 logins, 1 transfer`)
    expect(title).not.toContain('2026-12-01')
  })

  it('uses the singular in a bar tooltip for one login or one transfer', async () => {
    mockApi({
      g: days([
        [1, 1],
        [0, 2],
      ]),
    })
    const wrapper = mount(AdminView)
    await flushPromises()

    const titles = wrapper
      .findAll('[data-test="usage-chart"] [title]')
      .map((bar) => bar.attributes('title')?.split(': ')[1])
    expect(titles).toEqual(['1 login, 1 transfer', '0 logins, 2 transfers'])
  })

  it('says the overview periods in words, not (7d)', async () => {
    mockApi()
    const wrapper = mount(AdminView)
    await flushPromises()

    const terms = wrapper.findAll('dt').map((dt) => dt.text())
    expect(terms).toContain('Active users, last 7 days')
    expect(terms).toContain('Logins, last 7 days')
    expect(wrapper.text()).not.toContain('(7d)')
  })

  it('shows Never for a user who never logged in', async () => {
    mockApi({
      u: [
        user({ id: 'u1', username: 'alice', lastLoginAt: '2026-12-11T09:00:00Z' }),
        user({ id: 'u2', username: 'bob', lastLoginAt: null }),
      ],
    })
    const wrapper = mount(AdminView)
    await flushPromises()

    const lastLogins = wrapper
      .findAll('[data-test="users"] tbody tr')
      .map((row) => row.findAll('td')[4].text())
    expect(lastLogins[0]).toBe(new Date('2026-12-11T09:00:00Z').toLocaleDateString())
    expect(lastLogins[1]).toBe('Never')
    expect(wrapper.find('[data-test="users"]').text()).not.toContain('—')
  })

  it('uses the singular for one login or one transfer', async () => {
    mockApi({ g: days([[1, 1]]) })
    const wrapper = mount(AdminView)
    await flushPromises()

    expect(wrapper.find('[data-test="usage-chart"]').attributes('aria-label')).toBe(
      'Last 14 days: 1 login, 1 transfer',
    )
  })

  it('states each connection in text, not only in colour', async () => {
    mockApi({ u: [user({ absConnected: true, yotoConnected: false })] })
    const wrapper = mount(AdminView)
    await flushPromises()

    const [abs, yoto] = wrapper.findAll('[data-test="connection"]')
    expect(abs.text()).toBe('Audiobookshelf connected')
    expect(abs.find('svg').attributes('aria-hidden')).toBe('true')
    expect(abs.classes()).toContain('text-yoto-green-dark')
    expect(yoto.text()).toBe('Yoto not connected')
    expect(yoto.classes()).toContain('text-gray-500')
  })

  it('says Audiobookshelf, not ABS, in the Connected tile', async () => {
    mockApi({ o: overview({ absConnectedUsers: 3, yotoConnectedUsers: 2 }), u: [user()] })
    const wrapper = mount(AdminView)
    await flushPromises()

    const connected = wrapper
      .findAll('dl > div')
      .find((tile) => tile.find('dt').text() === 'Connected')
    expect(connected?.find('dd').text()).toBe('3 Audiobookshelf · 2 Yoto')
    expect(wrapper.text()).not.toMatch(/\bABS\b/)
  })

  it('shows the transfer success rate with at most one decimal place', async () => {
    mockApi({ o: overview({ transferSuccessRate: 87.5432 }) })
    const wrapper = mount(AdminView)
    await flushPromises()

    const success = wrapper
      .findAll('dl > div')
      .find((tile) => tile.find('dt').text() === 'Transfer success')
    expect(success?.find('dd').text()).toMatch(/^87[.,]5\s?%$/)
  })

  it('lines the digits up in the tiles and the number columns', async () => {
    mockApi({ u: [user()] })
    const wrapper = mount(AdminView)
    await flushPromises()

    expect(wrapper.findAll('dl dd').every((dd) => dd.classes().includes('tabular-nums'))).toBe(true)
    const cells = wrapper.findAll('[data-test="users"] tbody td')
    expect(cells[2].classes()).toContain('tabular-nums')
    expect(cells[3].classes()).toContain('tabular-nums')
  })

  it('marks an admin with an info StatusBadge that says Admin', async () => {
    mockApi({ u: [user({ isAdmin: true }), user({ id: 'u2', username: 'bob' })] })
    const wrapper = mount(AdminView)
    await flushPromises()

    const badges = wrapper.findAll('[data-test="admin-badge"]')
    expect(badges).toHaveLength(1)
    expect(badges[0].text()).toBe('Admin')
    expect(badges[0].attributes('data-tone')).toBe('info')
    expect(badges[0].classes()).not.toContain('text-yoto-blue')
  })

  it('gives each section a visible heading that labels it', async () => {
    mockApi({ u: [user()], g: days([[1, 1]]) })
    const wrapper = mount(AdminView)
    await flushPromises()

    const sections = ['overview', 'usage', 'users'].map((id) => wrapper.find(`[data-test="${id}"]`))
    const headings = sections.map((section) => {
      const heading = section.find('h2')
      expect(section.attributes('aria-labelledby')).toBe(heading.attributes('id'))
      expect(section.attributes('aria-label')).toBeUndefined()
      expect(heading.classes()).toEqual(expect.arrayContaining(['text-lg', 'font-semibold']))
      expect(heading.classes()).not.toContain('sr-only')
      return heading.text()
    })
    expect(headings).toEqual(['Totals', 'Last 14 days', 'Users'])

    const scroller = wrapper.find('[data-test="users-scroll"]')
    expect(scroller.attributes('role')).toBe('region')
    expect(scroller.attributes('tabindex')).toBe('0')
    expect(scroller.attributes('aria-label')).toBeUndefined()
    expect(scroller.attributes('aria-labelledby')).toBeUndefined()
  })

  it('shows the focused users table with the yoto-blue outline, not a ring forced colors removes', async () => {
    mockApi({ u: [user()] })
    const wrapper = mount(AdminView)
    await flushPromises()

    const classes = wrapper.find('[data-test="users-scroll"]').classes()
    expect(classes).toEqual(
      expect.arrayContaining([
        'focus-visible:outline-2',
        'focus-visible:outline-offset-2',
        'focus-visible:outline-yoto-blue',
      ]),
    )
    expect(classes).not.toContain('focus:outline-none')
    expect(classes.some((c) => c.includes('ring'))).toBe(false)
  })

  it('keeps each heading on screen while its part loads or fails', async () => {
    vi.mocked(adminApi.getOverview).mockRejectedValue(new Error('boom'))
    vi.mocked(adminApi.getUsers).mockRejectedValue(new Error('boom'))
    vi.mocked(adminApi.getUsage).mockRejectedValue(new Error('boom'))
    const wrapper = mount(AdminView)
    await flushPromises()

    expect(wrapper.findAll('h2').map((h) => h.text())).toEqual(['Totals', 'Last 14 days', 'Users'])
  })

  it('labels the users table and its column headers', async () => {
    mockApi({ u: [user({ isAdmin: true })] })
    const wrapper = mount(AdminView)
    await flushPromises()

    const table = wrapper.find('[data-test="users"] table')
    expect(table.find('caption').text()).toBe('Users')
    const headers = table.findAll('thead th')
    expect(headers).toHaveLength(5)
    expect(headers.every((th) => th.attributes('scope') === 'col')).toBe(true)
    expect(wrapper.find('[data-test="users-scroll"]').classes()).toContain('overflow-x-auto')
  })
})
