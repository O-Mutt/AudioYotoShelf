<script setup lang="ts">
import { computed, onMounted, reactive, ref } from 'vue'
import { adminApi } from '@/services/api'
import LoadingState from '@/components/common/LoadingState.vue'
import LoadError from '@/components/common/LoadError.vue'
import StatusBadge from '@/components/common/StatusBadge.vue'
import type { AdminOverview, AdminUser, UsagePoint } from '@/types'

type Part = 'overview' | 'users' | 'usage'

const overview = ref<AdminOverview | null>(null)
const users = ref<AdminUser[]>([])
const usage = ref<UsagePoint[]>([])
// One spinner for the first load, then each part shows its own loading and error state, so a
// failed request hides only what it feeds.
const isFirstLoad = ref(true)
const loading = reactive<Record<Part, boolean>>({ overview: true, users: true, usage: true })
const errors = reactive<Record<Part, string | null>>({ overview: null, users: null, usage: null })

// Each part shows its own inline error, so the global handler must not toast the same failure.
const SHOWS_OWN_ERROR = { silentErrors: true } as const

const ERROR_MESSAGES: Record<Part, string> = {
  overview: 'Could not load the usage totals.',
  users: 'Could not load the users.',
  usage: 'Could not load the last 14 days.',
}

async function load(part: Part, fetch: () => Promise<void>) {
  loading[part] = true
  errors[part] = null
  try {
    await fetch()
  } catch {
    errors[part] = ERROR_MESSAGES[part]
  } finally {
    loading[part] = false
  }
}

const loadOverview = () =>
  load('overview', async () => {
    overview.value = (await adminApi.getOverview(SHOWS_OWN_ERROR)).data
  })
const loadUsers = () =>
  load('users', async () => {
    users.value = (await adminApi.getUsers(SHOWS_OWN_ERROR)).data
  })
const loadUsage = () =>
  load('usage', async () => {
    usage.value = (await adminApi.getUsage(14, SHOWS_OWN_ERROR)).data
  })

onMounted(async () => {
  await Promise.allSettled([loadOverview(), loadUsers(), loadUsage()])
  isFirstLoad.value = false
})

const maxUsage = computed(() =>
  Math.max(1, ...usage.value.map((p) => Math.max(p.logins, p.transfers))),
)
const totalLogins = computed(() => usage.value.reduce((sum, p) => sum + p.logins, 0))
const totalTransfers = computed(() => usage.value.reduce((sum, p) => sum + p.transfers, 0))
const hasUsage = computed(() => totalLogins.value + totalTransfers.value > 0)
const usageSummary = computed(
  () =>
    `Last 14 days: ${plural(totalLogins.value, 'login')}, ${plural(totalTransfers.value, 'transfer')}`,
)

function plural(count: number, noun: string): string {
  return `${count} ${noun}${count === 1 ? '' : 's'}`
}

function connections(u: AdminUser) {
  return [
    { name: 'Audiobookshelf', connected: u.absConnected },
    { name: 'Yoto', connected: u.yotoConnected },
  ]
}

// The rate is a double, so it can carry many decimals.
const percentFormat = new Intl.NumberFormat(undefined, {
  style: 'percent',
  maximumFractionDigits: 1,
})

function fmtPercent(rate: number): string {
  return percentFormat.format(rate / 100)
}

function fmtDate(iso: string | null): string {
  return iso ? new Date(iso).toLocaleDateString() : 'Never'
}

function barHeight(value: number): string {
  return `${Math.round((value / maxUsage.value) * 100)}%`
}

function toDate(date: string): Date {
  return new Date(`${date}T00:00:00`)
}

function dayLabel(date: string): string {
  return toDate(date).toLocaleDateString(undefined, { month: 'numeric', day: 'numeric' })
}

function longDayLabel(date: string): string {
  return toDate(date).toLocaleDateString(undefined, { month: 'long', day: 'numeric' })
}

// 14 dates do not fit side by side at phone width. Below `sm` every other one is kept, counted
// back from the newest day so today always has a label.
function isAlternateLabel(index: number): boolean {
  return (usage.value.length - 1 - index) % 2 === 1
}
</script>

<template>
  <div class="space-y-6">
    <h1 class="text-2xl font-bold text-gray-900">Admin · Usage</h1>

    <LoadingState v-if="isFirstLoad" label="Loading usage…" />

    <template v-else>
      <section aria-labelledby="totals-heading" data-test="overview">
        <h2 id="totals-heading" class="text-lg font-semibold mb-4">Totals</h2>
        <LoadingState v-if="loading.overview" label="Loading usage totals…" />
        <div v-else-if="errors.overview" class="card p-0">
          <LoadError :message="errors.overview" @retry="loadOverview" />
        </div>
        <div v-else-if="overview" class="space-y-4">
          <dl class="grid grid-cols-2 md:grid-cols-4 gap-4">
            <div class="card p-4 flex flex-col-reverse justify-end">
              <dt class="text-sm text-gray-500">Total users</dt>
              <dd class="text-3xl font-bold text-gray-900 tabular-nums">
                {{ overview.totalUsers }}
              </dd>
            </div>
            <div class="card p-4 flex flex-col-reverse justify-end">
              <dt class="text-sm text-gray-500">Active users, last 7 days</dt>
              <dd class="text-3xl font-bold text-gray-900 tabular-nums">
                {{ overview.activeUsers7d }}
              </dd>
            </div>
            <div class="card p-4 flex flex-col-reverse justify-end">
              <dt class="text-sm text-gray-500">Logins, last 7 days</dt>
              <dd class="text-3xl font-bold text-gray-900 tabular-nums">{{ overview.logins7d }}</dd>
            </div>
            <div class="card p-4 flex flex-col-reverse justify-end">
              <dt class="text-sm text-gray-500">Transfers</dt>
              <dd class="text-3xl font-bold text-gray-900 tabular-nums">
                {{ overview.totalTransfers }}
              </dd>
            </div>
          </dl>

          <dl class="grid grid-cols-2 md:grid-cols-4 gap-4 text-sm">
            <div class="card p-4 flex flex-col-reverse justify-end">
              <dt class="text-gray-500">Connected</dt>
              <dd class="font-medium text-gray-900 tabular-nums">
                {{ overview.absConnectedUsers }} Audiobookshelf ·
                {{ overview.yotoConnectedUsers }} Yoto
              </dd>
            </div>
            <div class="card p-4 flex flex-col-reverse justify-end">
              <dt class="text-gray-500">Total logins</dt>
              <dd class="font-medium text-gray-900 tabular-nums">{{ overview.totalLogins }}</dd>
            </div>
            <div class="card p-4 flex flex-col-reverse justify-end">
              <dt class="text-gray-500">Transfer success</dt>
              <dd class="font-medium text-gray-900 tabular-nums">
                {{ fmtPercent(overview.transferSuccessRate) }}
              </dd>
            </div>
            <div class="card p-4 flex flex-col-reverse justify-end">
              <dt class="text-gray-500">Admins</dt>
              <dd class="font-medium text-gray-900 tabular-nums">{{ overview.adminUsers }}</dd>
            </div>
          </dl>
        </div>
      </section>

      <section class="card p-4 sm:p-6" aria-labelledby="usage-heading" data-test="usage">
        <h2 id="usage-heading" class="text-lg font-semibold mb-4">Last 14 days</h2>
        <LoadingState v-if="loading.usage" label="Loading the last 14 days…" />
        <LoadError v-else-if="errors.usage" :message="errors.usage" @retry="loadUsage" />
        <p
          v-else-if="!hasUsage"
          data-test="usage-empty"
          class="py-12 text-center text-sm text-gray-500"
        >
          No logins or transfers in the last 14 days.
        </p>
        <template v-else>
          <div
            role="img"
            :aria-label="usageSummary"
            data-test="usage-chart"
            class="flex items-end gap-1 h-40"
          >
            <div
              v-for="(p, i) in usage"
              :key="p.date"
              class="flex-1 min-w-0 flex flex-col items-center justify-end h-full"
            >
              <div
                class="w-full flex items-end justify-center gap-0.5 h-full"
                :title="`${longDayLabel(p.date)}: ${plural(p.logins, 'login')}, ${plural(p.transfers, 'transfer')}`"
              >
                <div
                  class="w-1/2 bg-yoto-blue rounded-t"
                  :style="{ height: barHeight(p.logins) }"
                />
                <div
                  class="w-1/2 bg-yoto-green-dark rounded-t"
                  data-test="transfers-bar"
                  :style="{ height: barHeight(p.transfers) }"
                />
              </div>
              <div
                class="text-xs text-gray-500 mt-1 whitespace-nowrap"
                :class="{ 'invisible sm:visible': isAlternateLabel(i) }"
              >
                {{ dayLabel(p.date) }}
              </div>
            </div>
          </div>
          <table class="sr-only" data-test="usage-table">
            <caption>
              Logins and transfers per day
            </caption>
            <thead>
              <tr>
                <th scope="col">Day</th>
                <th scope="col">Logins</th>
                <th scope="col">Transfers</th>
              </tr>
            </thead>
            <tbody>
              <tr v-for="p in usage" :key="p.date">
                <th scope="row">{{ longDayLabel(p.date) }}</th>
                <td>{{ p.logins }}</td>
                <td>{{ p.transfers }}</td>
              </tr>
            </tbody>
          </table>
          <div class="flex gap-4 mt-3 text-xs text-gray-500" aria-hidden="true">
            <span class="flex items-center gap-1">
              <span class="w-3 h-3 bg-yoto-blue rounded-sm inline-block" /> Logins
            </span>
            <span class="flex items-center gap-1">
              <span
                class="w-3 h-3 bg-yoto-green-dark rounded-sm inline-block"
                data-test="transfers-swatch"
              />
              Transfers
            </span>
          </div>
        </template>
      </section>

      <section class="card p-0" aria-labelledby="users-heading" data-test="users">
        <h2 id="users-heading" class="text-lg font-semibold px-4 pt-4 pb-3">Users</h2>
        <LoadingState v-if="loading.users" label="Loading users…" />
        <LoadError v-else-if="errors.users" :message="errors.users" @retry="loadUsers" />
        <!-- A scrolling region needs focus so keyboard users can scroll it. -->
        <div
          v-else
          class="overflow-x-auto rounded-xl focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-yoto-blue"
          role="region"
          tabindex="0"
          data-test="users-scroll"
        >
          <table class="min-w-full divide-y divide-gray-200 text-sm whitespace-nowrap">
            <caption class="sr-only">
              Users
            </caption>
            <thead class="bg-gray-50">
              <tr>
                <th scope="col" class="px-4 py-2 text-left font-medium text-gray-500">User</th>
                <th scope="col" class="px-4 py-2 text-left font-medium text-gray-500">
                  Connections
                </th>
                <th scope="col" class="px-4 py-2 text-right font-medium text-gray-500">Logins</th>
                <th scope="col" class="px-4 py-2 text-right font-medium text-gray-500">
                  Transfers
                </th>
                <th scope="col" class="px-4 py-2 text-left font-medium text-gray-500">
                  Last login
                </th>
              </tr>
            </thead>
            <tbody class="divide-y divide-gray-100">
              <tr v-for="u in users" :key="u.id">
                <td class="px-4 py-2">
                  <span class="font-medium text-gray-900">{{ u.username }}</span>
                  <StatusBadge v-if="u.isAdmin" tone="info" class="ml-2" data-test="admin-badge">
                    Admin
                  </StatusBadge>
                </td>
                <td class="px-4 py-2">
                  <span class="inline-flex items-center gap-3">
                    <span
                      v-for="service in connections(u)"
                      :key="service.name"
                      data-test="connection"
                      class="inline-flex items-center gap-1"
                      :class="service.connected ? 'text-yoto-green-dark' : 'text-gray-500'"
                    >
                      <svg
                        v-if="service.connected"
                        aria-hidden="true"
                        xmlns="http://www.w3.org/2000/svg"
                        class="h-4 w-4"
                        fill="none"
                        viewBox="0 0 24 24"
                        stroke-width="2"
                        stroke="currentColor"
                      >
                        <path
                          stroke-linecap="round"
                          stroke-linejoin="round"
                          d="M4.5 12.75l6 6 9-13.5"
                        />
                      </svg>
                      <svg
                        v-else
                        aria-hidden="true"
                        xmlns="http://www.w3.org/2000/svg"
                        class="h-4 w-4"
                        fill="none"
                        viewBox="0 0 24 24"
                        stroke-width="2"
                        stroke="currentColor"
                      >
                        <path stroke-linecap="round" stroke-linejoin="round" d="M5 12h14" />
                      </svg>
                      {{ service.name }}
                      <span class="sr-only">{{
                        service.connected ? 'connected' : 'not connected'
                      }}</span>
                    </span>
                  </span>
                </td>
                <td class="px-4 py-2 text-right text-gray-700 tabular-nums">{{ u.loginCount }}</td>
                <td class="px-4 py-2 text-right text-gray-700 tabular-nums">
                  {{ u.transferCount }}
                </td>
                <td class="px-4 py-2 text-gray-600">{{ fmtDate(u.lastLoginAt) }}</td>
              </tr>
              <tr v-if="users.length === 0">
                <td colspan="5" class="px-4 py-6 text-center text-gray-500">No users yet.</td>
              </tr>
            </tbody>
          </table>
        </div>
      </section>
    </template>
  </div>
</template>
