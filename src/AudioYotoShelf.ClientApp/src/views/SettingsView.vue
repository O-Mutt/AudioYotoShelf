<script setup lang="ts">
import { computed, nextTick, onMounted, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import LoadingState from '@/components/common/LoadingState.vue'
import { useConfirm } from '@/composables/useConfirm'
import { useToast } from '@/composables/useToast'
import { useConnectionStore } from '@/stores/connectionStore'

const MIN_AGE = 0
const MAX_AGE = 18

const connectionStore = useConnectionStore()
const router = useRouter()
const route = useRoute()
const { confirm } = useConfirm()
const toast = useToast()

// Injected by vite.config.ts at build time; absent in unit tests and older builds.
const appVersion = import.meta.env.VITE_APP_VERSION

// Status is null until the startup probe in App.vue answers. Every value below falls back to
// something that looks real (ages 5 to 10, "Disconnected"), so nothing is shown before then.
const isStatusLoaded = computed(() => connectionStore.status !== null)

const minAge = ref(0)
const maxAge = ref(0)
const isSavingAges = ref(false)
const ageError = ref<string | null>(null)

watch(
  () => connectionStore.status,
  (status) => {
    if (!status) return
    minAge.value = status.defaultMinAge
    maxAge.value = status.defaultMaxAge
  },
  { immediate: true },
)

const areAgesChanged = computed(
  () =>
    minAge.value !== connectionStore.status?.defaultMinAge ||
    maxAge.value !== connectionStore.status?.defaultMaxAge,
)
// The server rejects an equal pair too (AgeRange.IsMinBelowMax), so say so before it is sent.
const isAgeRangeValid = computed(() => minAge.value < maxAge.value)

// A slider otherwise reads out a bare number.
function yearsText(age: number): string {
  return age === 1 ? '1 year' : `${age} years`
}

async function saveAges() {
  if (!isAgeRangeValid.value) return
  isSavingAges.value = true
  ageError.value = null
  try {
    await connectionStore.updateSettings({
      defaultMinAge: minAge.value,
      defaultMaxAge: maxAge.value,
    })
    toast.success('Default age range saved')
  } catch {
    ageError.value = 'Could not save the age range. Try again.'
  } finally {
    isSavingAges.value = false
  }
}

// Set when Yoto sends the browser back here after a refused sign-in (?yotoError=).
const yotoReturnError = ref<string | null>(null)
const isOpeningYoto = ref(false)
const isDisconnectingYoto = ref(false)
const connectYotoButton = ref<HTMLButtonElement | null>(null)
const yotoError = computed(() => yotoReturnError.value ?? connectionStore.error)
const yotoSummary = computed(() => {
  if (connectionStore.yotoNeedsReconnect) return 'Yoto sign-in expired'
  return connectionStore.isYotoConnected ? 'Signed in to Yoto' : 'Optional'
})
const yotoBadge = computed(() => {
  if (connectionStore.yotoNeedsReconnect) return 'Reconnect needed'
  return connectionStore.isYotoConnected ? 'Connected' : 'Not connected'
})

onMounted(() => {
  const { yoto, yotoError: returned, ...rest } = route.query
  if (yoto === undefined && returned === undefined) return
  if (yoto === 'connected') toast.success('Yoto connected')
  if (typeof returned === 'string') yotoReturnError.value = `Yoto sign-in failed: ${returned}`
  // Drop the result from the address, so a reload does not say it again.
  router.replace({ query: rest })
})

async function startYotoAuth() {
  yotoReturnError.value = null
  isOpeningYoto.value = true
  await connectionStore.startYotoAuth('settings')
  // The store stays loading only while the browser is leaving for Yoto; a failure clears it, and
  // then the button must come back.
  isOpeningYoto.value = connectionStore.isLoading
}

async function disconnectYoto() {
  const ok = await confirm({
    title: 'Disconnect Yoto',
    message:
      'Disconnect your Yoto account? Cards already on Yoto stay there. A transfer that is running stops at its next Yoto step.',
    confirmText: 'Disconnect',
    variant: 'danger',
  })
  if (!ok) return
  isDisconnectingYoto.value = true
  try {
    await connectionStore.disconnectYoto()
    toast.success('Yoto disconnected')
    // The Disconnect button is gone, so focus would fall back to <body>.
    await nextTick()
    connectYotoButton.value?.focus()
  } catch {
    toast.error('Could not disconnect Yoto. Try again.')
  } finally {
    isDisconnectingYoto.value = false
  }
}

async function changeAbsAccount() {
  const ok = await confirm({
    title: 'Change Audiobookshelf account',
    message:
      'Log out and sign in with another Audiobookshelf account? The server URL stays filled in.',
    confirmText: 'Change account',
  })
  if (!ok) return
  const absUrl = connectionStore.status?.audiobookshelfUrl
  connectionStore.logout()
  router.push({ path: '/setup', query: absUrl ? { absUrl } : {} })
}

async function logout() {
  const ok = await confirm({
    title: 'Log out',
    message: 'Log out of AudioYotoShelf? You will need to sign in to Audiobookshelf again.',
    confirmText: 'Log out',
    variant: 'danger',
  })
  if (!ok) return
  connectionStore.logout()
  router.push('/setup')
}
</script>

<template>
  <div class="max-w-2xl mx-auto space-y-6">
    <h1 class="text-2xl font-bold text-gray-900">Settings</h1>

    <LoadingState v-if="!isStatusLoaded" data-test="status-loading" label="Loading settings…" />

    <template v-else>
      <!-- Connection Status -->
      <div class="card">
        <h2 class="text-lg font-semibold mb-4">Connections</h2>
        <div class="divide-y divide-gray-100">
          <div data-test="abs-row" class="pb-4">
            <div class="flex items-center justify-between gap-3">
              <div class="min-w-0">
                <p class="font-medium text-gray-700">Audiobookshelf</p>
                <p class="text-sm text-gray-500 break-all">
                  {{
                    connectionStore.isAbsConnected
                      ? connectionStore.status?.audiobookshelfUrl
                      : 'Not connected'
                  }}
                </p>
              </div>
              <span
                data-test="abs-badge"
                class="inline-flex shrink-0 items-center gap-1 px-3 py-1 rounded-full text-sm font-medium"
                :class="
                  connectionStore.isAbsConnected
                    ? 'bg-yoto-green/15 text-green-700'
                    : 'bg-yoto-red/10 text-yoto-red'
                "
              >
                <svg
                  v-if="connectionStore.isAbsConnected"
                  aria-hidden="true"
                  xmlns="http://www.w3.org/2000/svg"
                  class="h-4 w-4"
                  fill="none"
                  viewBox="0 0 24 24"
                  stroke-width="2"
                  stroke="currentColor"
                >
                  <path stroke-linecap="round" stroke-linejoin="round" d="M4.5 12.75l6 6 9-13.5" />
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
                {{ connectionStore.isAbsConnected ? 'Connected' : 'Disconnected' }}
              </span>
            </div>
            <div class="mt-3 flex flex-wrap gap-2">
              <button
                type="button"
                data-test="abs-change-account"
                class="btn-secondary"
                @click="changeAbsAccount"
              >
                Change account
              </button>
            </div>
          </div>

          <div data-test="yoto-row" class="pt-4">
            <div class="flex items-center justify-between gap-3">
              <div class="min-w-0">
                <p class="font-medium text-gray-700">Yoto</p>
                <p class="text-sm text-gray-500">
                  {{ yotoSummary }}
                </p>
              </div>
              <!-- Yoto is optional, so not being connected is a state, not a failure. -->
              <span
                data-test="yoto-badge"
                class="inline-flex shrink-0 items-center gap-1 px-3 py-1 rounded-full text-sm font-medium"
                :class="
                  connectionStore.yotoNeedsReconnect
                    ? 'bg-amber-100 text-amber-700'
                    : connectionStore.isYotoConnected
                      ? 'bg-yoto-green/15 text-green-700'
                      : 'bg-gray-100 text-gray-700'
                "
              >
                <svg
                  v-if="connectionStore.yotoNeedsReconnect"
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
                    d="M12 9v3.75m-9.303 3.376c-.866 1.5.217 3.374 1.948 3.374h14.71c1.73 0 2.813-1.874 1.948-3.374L13.949 3.378c-.866-1.5-3.032-1.5-3.898 0L2.697 16.126zM12 15.75h.007v.008H12v-.008z"
                  />
                </svg>
                <svg
                  v-else-if="connectionStore.isYotoConnected"
                  aria-hidden="true"
                  xmlns="http://www.w3.org/2000/svg"
                  class="h-4 w-4"
                  fill="none"
                  viewBox="0 0 24 24"
                  stroke-width="2"
                  stroke="currentColor"
                >
                  <path stroke-linecap="round" stroke-linejoin="round" d="M4.5 12.75l6 6 9-13.5" />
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
                {{ yotoBadge }}
              </span>
            </div>
            <div class="mt-3 flex flex-wrap gap-2">
              <template v-if="connectionStore.isYotoConnected">
                <button
                  type="button"
                  data-test="yoto-reconnect"
                  :class="connectionStore.yotoNeedsReconnect ? 'btn-primary' : 'btn-secondary'"
                  :disabled="isOpeningYoto || isDisconnectingYoto"
                  @click="startYotoAuth"
                >
                  {{ isOpeningYoto ? 'Opening Yoto…' : 'Reconnect' }}
                </button>
                <button
                  type="button"
                  data-test="yoto-disconnect"
                  class="btn-secondary text-yoto-red"
                  :disabled="isOpeningYoto || isDisconnectingYoto"
                  @click="disconnectYoto"
                >
                  {{ isDisconnectingYoto ? 'Disconnecting…' : 'Disconnect' }}
                </button>
              </template>
              <button
                v-else
                ref="connectYotoButton"
                type="button"
                data-test="yoto-connect"
                class="btn-primary"
                :disabled="isOpeningYoto"
                @click="startYotoAuth"
              >
                {{ isOpeningYoto ? 'Opening Yoto…' : 'Connect Yoto' }}
              </button>
            </div>
            <p
              v-if="yotoError"
              data-test="yoto-error"
              role="alert"
              class="mt-3 text-sm text-yoto-red"
            >
              {{ yotoError }}
            </p>
          </div>
        </div>
      </div>

      <!-- Default Age Range -->
      <form class="card" @submit.prevent="saveAges">
        <h2 class="text-lg font-semibold mb-4">Default Age Range</h2>
        <p class="text-sm text-gray-500 mb-4">
          Default age range used when no metadata signals are found.
        </p>
        <div class="grid grid-cols-1 sm:grid-cols-2 gap-6">
          <div>
            <label for="default-min-age" class="block text-sm font-medium text-gray-700 mb-1">
              Min Age: {{ minAge }}
            </label>
            <input
              id="default-min-age"
              v-model.number="minAge"
              data-test="min-age"
              type="range"
              :min="MIN_AGE"
              :max="MAX_AGE"
              class="w-full h-11 accent-yoto-blue"
              :aria-valuetext="yearsText(minAge)"
              :aria-invalid="!isAgeRangeValid"
              :aria-describedby="isAgeRangeValid ? undefined : 'age-error'"
            />
          </div>
          <div>
            <label for="default-max-age" class="block text-sm font-medium text-gray-700 mb-1">
              Max Age: {{ maxAge }}
            </label>
            <input
              id="default-max-age"
              v-model.number="maxAge"
              data-test="max-age"
              type="range"
              :min="MIN_AGE"
              :max="MAX_AGE"
              class="w-full h-11 accent-yoto-blue"
              :aria-valuetext="yearsText(maxAge)"
              :aria-invalid="!isAgeRangeValid"
              :aria-describedby="isAgeRangeValid ? undefined : 'age-error'"
            />
          </div>
        </div>
        <p
          v-if="!isAgeRangeValid || ageError"
          id="age-error"
          data-test="age-error"
          role="alert"
          class="mt-3 text-sm text-yoto-red"
        >
          {{ isAgeRangeValid ? ageError : 'Min age must be lower than max age.' }}
        </p>
        <button
          type="submit"
          data-test="save-ages"
          class="btn-primary mt-4"
          :disabled="!areAgesChanged || !isAgeRangeValid || isSavingAges"
        >
          {{ isSavingAges ? 'Saving…' : 'Save age range' }}
        </button>
      </form>

      <!-- About -->
      <div class="card">
        <h2 class="text-lg font-semibold mb-2">About AudioYotoShelf</h2>
        <p class="text-sm text-gray-500">
          Bridge your Audiobookshelf library to Yoto MYO cards. Transfer audiobooks with
          auto-generated pixel art chapter icons.
        </p>
        <div class="mt-3 text-xs text-gray-500 space-y-1">
          <p v-if="appVersion" data-test="app-version">Version {{ appVersion }}</p>
          <p v-if="connectionStore.status?.hangfireDashboardEnabled">
            <a
              href="/hangfire"
              target="_blank"
              rel="noopener"
              data-test="hangfire-link"
              class="inline-flex items-center min-h-11 text-yoto-blue hover:underline"
            >
              Hangfire Dashboard (Background Jobs, opens in a new tab)
            </a>
          </p>
        </div>
      </div>

      <!-- Log out loses nothing (sign in again and everything is there), so it is not a danger. -->
      <div data-test="account" class="card">
        <h2 class="text-lg font-semibold mb-4">Account</h2>
        <button data-test="log-out" @click="logout" class="btn-secondary">Log out</button>
      </div>
    </template>
  </div>
</template>
