<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useRouter } from 'vue-router'
import { useConfirm } from '@/composables/useConfirm'
import { useToast } from '@/composables/useToast'
import { useConnectionStore } from '@/stores/connectionStore'

const MIN_AGE = 0
const MAX_AGE = 18

const connectionStore = useConnectionStore()
const router = useRouter()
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

function goToSetup() {
  router.push('/setup')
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

    <p
      v-if="!isStatusLoaded"
      data-test="status-loading"
      role="status"
      class="card text-sm text-gray-500"
    >
      Loading settings...
    </p>

    <template v-else>
      <!-- Connection Status -->
      <div class="card">
        <h2 class="text-lg font-semibold mb-4">Connections</h2>
        <div class="space-y-3">
          <div class="flex items-center justify-between">
            <div>
              <p class="font-medium text-gray-700">Audiobookshelf</p>
              <p class="text-sm text-gray-500">
                {{
                  connectionStore.isAbsConnected
                    ? connectionStore.status?.audiobookshelfUrl
                    : 'Not connected'
                }}
              </p>
            </div>
            <span
              data-test="abs-badge"
              class="px-3 py-1 rounded-full text-sm font-medium"
              :class="
                connectionStore.isAbsConnected
                  ? 'bg-green-100 text-green-700'
                  : 'bg-red-100 text-red-700'
              "
            >
              {{ connectionStore.isAbsConnected ? 'Connected' : 'Disconnected' }}
            </span>
          </div>

          <div class="flex items-center justify-between">
            <div>
              <p class="font-medium text-gray-700">Yoto</p>
              <p class="text-sm text-gray-500">
                {{ connectionStore.isYotoConnected ? 'OAuth authorized' : 'Optional' }}
              </p>
            </div>
            <!-- Yoto is optional, so not being connected is a state, not a failure. -->
            <span
              data-test="yoto-badge"
              class="px-3 py-1 rounded-full text-sm font-medium"
              :class="
                connectionStore.isYotoConnected
                  ? 'bg-green-100 text-green-700'
                  : 'bg-gray-100 text-gray-700'
              "
            >
              {{ connectionStore.isYotoConnected ? 'Connected' : 'Not connected' }}
            </span>
          </div>
        </div>

        <button @click="goToSetup" class="btn-secondary mt-4">Manage Connections</button>
      </div>

      <!-- Default Age Range -->
      <form class="card" @submit.prevent="saveAges">
        <h2 class="text-lg font-semibold mb-4">Default Age Range</h2>
        <p class="text-sm text-gray-500 mb-4">
          Default age range used when no metadata signals are found.
        </p>
        <div class="grid grid-cols-2 gap-6">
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
              class="w-full accent-yoto-blue"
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
              class="w-full accent-yoto-blue"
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
          class="mt-3 text-sm text-red-600"
        >
          {{ isAgeRangeValid ? ageError : 'Min age must be lower than max age.' }}
        </p>
        <button
          type="submit"
          data-test="save-ages"
          class="btn-primary mt-4"
          :disabled="!areAgesChanged || !isAgeRangeValid || isSavingAges"
        >
          {{ isSavingAges ? 'Saving...' : 'Save age range' }}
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
              class="text-yoto-blue hover:underline"
            >
              Hangfire Dashboard (Background Jobs, opens in a new tab)
            </a>
          </p>
        </div>
      </div>

      <!-- Danger Zone -->
      <div class="card border-red-200">
        <h2 class="text-lg font-semibold text-red-600 mb-4">Danger Zone</h2>
        <button data-test="log-out" @click="logout" class="btn-danger">Log out</button>
      </div>
    </template>
  </div>
</template>
