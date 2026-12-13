<script setup lang="ts">
import { computed, nextTick, onMounted, ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { authApi } from '@/services/api'
import { useConnectionStore } from '@/stores/connectionStore'
import type { AbsConnectRequest } from '@/types'
import { yotoSignInErrorFromQuery } from '@/utils/yotoSignInError'

type AbsSignInMethod = 'password' | 'apiKey'

// A plain link, not an API call: this is a top-level navigation to the identity provider and back.
const SSO_START_URL = '/api/auth/abs/sso/start'

// Why the server sent the person back here without connecting them. A Map rather than an object
// so an arbitrary ?sso= value from the address bar cannot land on an inherited property.
const SSO_NOTICES = new Map([
  ['expired', 'That sign-in expired. Try again.'],
  ['unavailable', "Single sign-on isn't available right now. Use an API key or password instead."],
])

const router = useRouter()
const route = useRoute()
const connectionStore = useConnectionStore()

const ssoNotice = computed(() => SSO_NOTICES.get(String(route.query.sso ?? '')) ?? null)
// Set when Yoto sends the browser back here after a refused sign-in (?yotoError=).
const yotoReturnError = ref(yotoSignInErrorFromQuery(route.query))

// ABS form
const isServerUrlLocked = ref(false)
// Single sign-on only works against the configured server, so it is offered exactly when the URL
// is locked. When it has just failed, skip straight to the methods that might work.
const isUsingOtherMethod = ref(route.query.sso === 'unavailable')
const isSsoOffered = computed(() => isServerUrlLocked.value)
const isFormShown = computed(() => !isSsoOffered.value || isUsingOtherMethod.value)
const signInMethod = ref<AbsSignInMethod>('password')
// Never guessed: a guessed default gets posted to a locked server and rejected with a 400 the
// person cannot act on. Filled in only by Settings' "Change account" (?absUrl=), with the URL the
// person was already using.
const absUrl = ref(typeof route.query.absUrl === 'string' ? route.query.absUrl : '')
const absUsername = ref('')
const absPassword = ref('')
const absApiKey = ref('')
const formError = ref<string | null>(null)
// Until the options arrive we cannot tell the URL form from single sign-on; showing either one
// first makes the card jump when the answer is the other.
const areOptionsLoaded = ref(false)
const isOpeningYoto = ref(false)
const isPasswordShown = ref(false)
const isApiKeyShown = ref(false)
const yotoHeading = ref<HTMLHeadingElement | null>(null)

// The store's error belongs to whichever step made the last request: before Audiobookshelf
// connects that is the connect, after it the Yoto redirect.
const absError = computed(
  () => formError.value ?? (connectionStore.isAbsConnected ? null : connectionStore.error),
)
const yotoStartError = computed(
  () => yotoReturnError.value ?? (connectionStore.isAbsConnected ? connectionStore.error : null),
)
// A missing URL is the URL's fault; anything the server rejects is the credentials'.
const isUrlInvalid = computed(() => formError.value !== null)
const areCredentialsInvalid = computed(() => formError.value === null && absError.value !== null)

// Drop the Yoto result from the address, so a reload does not say it again.
function clearYotoReturn() {
  const { yotoError: returned, yotoErrorDetail: detail, ...rest } = route.query
  if (returned !== undefined || detail !== undefined) router.replace({ query: rest })
}

onMounted(async () => {
  clearYotoReturn()
  try {
    const { data } = await authApi.getAbsConnectOptions()
    isServerUrlLocked.value = data.isServerUrlLocked
  } catch (err: unknown) {
    // Older servers lack this endpoint; asking for the URL is the safe fallback.
    console.warn('Could not load Audiobookshelf connect options', err)
    isServerUrlLocked.value = false
  } finally {
    areOptionsLoaded.value = true
  }
})

function buildConnectRequest(): AbsConnectRequest {
  const server = isServerUrlLocked.value ? {} : { baseUrl: absUrl.value }
  const credentials =
    signInMethod.value === 'apiKey'
      ? { apiKey: absApiKey.value }
      : { username: absUsername.value, password: absPassword.value }
  return { ...server, ...credentials }
}

async function connectAbs() {
  // Not just the `required` attribute: the browser enforces that, nothing else does.
  if (!isServerUrlLocked.value && !absUrl.value.trim()) {
    formError.value = 'Enter your Audiobookshelf server URL'
    return
  }
  formError.value = null
  await connectionStore.connectToAbs(buildConnectRequest())
  if (!connectionStore.isAbsConnected) return
  // The form, and the Connect button that had focus, are gone now, so focus would fall back to
  // <body>. Hand it to the next step, so a keyboard or screen-reader user carries on from there.
  await nextTick()
  yotoHeading.value?.focus()
}

async function startYotoAuth() {
  yotoReturnError.value = null
  isOpeningYoto.value = true
  await connectionStore.startYotoAuth()
  // The store stays loading only while the browser is leaving for Yoto; a failure or an early
  // return clears it, and then the button must come back.
  isOpeningYoto.value = connectionStore.isLoading
}

function goToLibrary() {
  router.push('/library')
}
</script>

<template>
  <div class="max-w-lg mx-auto space-y-8">
    <div class="text-center">
      <h1 class="text-3xl font-bold text-gray-900">Welcome to AudioYotoShelf</h1>
      <p class="mt-2 text-gray-500">
        Connect your Audiobookshelf and Yoto accounts to get started.
      </p>
    </div>

    <!-- Step 1: Audiobookshelf -->
    <div class="card">
      <div class="flex items-center justify-between mb-4">
        <h2 class="text-lg font-semibold">1. Connect Audiobookshelf</h2>
        <span
          v-if="connectionStore.isAbsConnected"
          data-test="abs-connected"
          class="inline-flex items-center gap-1 text-sm text-yoto-green-dark font-medium"
        >
          <svg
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
          Connected
        </span>
      </div>

      <p
        v-if="!connectionStore.isAbsConnected && !areOptionsLoaded"
        data-test="options-loading"
        role="status"
        class="text-sm text-gray-500"
      >
        Checking server…
      </p>

      <div v-else-if="!connectionStore.isAbsConnected && isSsoOffered" class="space-y-3">
        <p
          v-if="ssoNotice"
          data-test="sso-notice"
          role="status"
          class="text-sm text-yoto-orange-dark"
        >
          {{ ssoNotice }}
        </p>
        <a
          :href="SSO_START_URL"
          data-test="sso-connect"
          class="btn-primary block w-full py-3 text-center"
        >
          Connect with single sign-on
        </a>
        <button
          v-if="!isUsingOtherMethod"
          type="button"
          data-test="other-methods"
          class="block w-full min-h-11 rounded-lg text-sm text-gray-500 underline focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-yoto-blue"
          @click="isUsingOtherMethod = true"
        >
          Sign in with a password or API key instead
        </button>
      </div>

      <form
        v-if="!connectionStore.isAbsConnected && areOptionsLoaded && isFormShown"
        @submit.prevent="connectAbs"
        :class="{ 'mt-4': isSsoOffered }"
        class="space-y-4"
      >
        <div v-if="!isServerUrlLocked">
          <label for="abs-url" class="block text-sm font-medium text-gray-700 mb-1">
            Server URL
          </label>
          <input
            id="abs-url"
            v-model="absUrl"
            data-test="abs-url"
            type="url"
            class="input-field"
            placeholder="http://localhost:13378"
            autocomplete="url"
            :aria-invalid="isUrlInvalid"
            :aria-describedby="isUrlInvalid ? 'abs-error' : undefined"
            required
          />
        </div>

        <div class="flex gap-2" role="group" aria-label="Sign-in method">
          <button
            type="button"
            data-test="method-password"
            :class="signInMethod === 'password' ? 'btn-primary' : 'btn-secondary'"
            :aria-pressed="signInMethod === 'password'"
            class="flex-1"
            @click="signInMethod = 'password'"
          >
            Password
          </button>
          <button
            type="button"
            data-test="method-api-key"
            :class="signInMethod === 'apiKey' ? 'btn-primary' : 'btn-secondary'"
            :aria-pressed="signInMethod === 'apiKey'"
            class="flex-1"
            @click="signInMethod = 'apiKey'"
          >
            API key
          </button>
        </div>

        <template v-if="signInMethod === 'password'">
          <div>
            <label for="abs-username" class="block text-sm font-medium text-gray-700 mb-1">
              Username
            </label>
            <input
              id="abs-username"
              v-model="absUsername"
              data-test="abs-username"
              type="text"
              class="input-field"
              autocomplete="username"
              :aria-invalid="areCredentialsInvalid"
              :aria-describedby="areCredentialsInvalid ? 'abs-error' : undefined"
              required
            />
          </div>
          <div>
            <label for="abs-password" class="block text-sm font-medium text-gray-700 mb-1">
              Password
            </label>
            <div class="relative">
              <input
                id="abs-password"
                v-model="absPassword"
                data-test="abs-password"
                :type="isPasswordShown ? 'text' : 'password'"
                class="input-field pr-20"
                autocomplete="current-password"
                :aria-invalid="areCredentialsInvalid"
                :aria-describedby="areCredentialsInvalid ? 'abs-error' : undefined"
                required
              />
              <button
                type="button"
                data-test="toggle-password"
                class="absolute right-0 top-1/2 -translate-y-1/2 h-11 min-w-11 px-3 text-sm font-medium text-yoto-blue rounded-lg focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-yoto-blue"
                aria-controls="abs-password"
                :aria-pressed="isPasswordShown"
                @click="isPasswordShown = !isPasswordShown"
              >
                {{ isPasswordShown ? 'Hide' : 'Show' }}<span class="sr-only"> password</span>
              </button>
            </div>
          </div>
        </template>

        <div v-else>
          <label for="abs-api-key" class="block text-sm font-medium text-gray-700 mb-1">
            API key
          </label>
          <div class="relative">
            <input
              id="abs-api-key"
              v-model="absApiKey"
              data-test="abs-api-key"
              :type="isApiKeyShown ? 'text' : 'password'"
              class="input-field pr-20"
              autocomplete="off"
              :aria-invalid="areCredentialsInvalid"
              :aria-describedby="
                areCredentialsInvalid ? 'abs-api-key-help abs-error' : 'abs-api-key-help'
              "
              required
            />
            <button
              type="button"
              data-test="toggle-api-key"
              class="absolute right-0 top-1/2 -translate-y-1/2 h-11 min-w-11 px-3 text-sm font-medium text-yoto-blue rounded-lg focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-yoto-blue"
              aria-controls="abs-api-key"
              :aria-pressed="isApiKeyShown"
              @click="isApiKeyShown = !isApiKeyShown"
            >
              {{ isApiKeyShown ? 'Hide' : 'Show' }}<span class="sr-only"> API key</span>
            </button>
          </div>
          <p id="abs-api-key-help" class="mt-1 text-xs text-gray-500">
            For accounts that sign in to Audiobookshelf with single sign-on. An Audiobookshelf admin
            creates one under Settings &rarr; API Keys.
          </p>
        </div>
        <button type="submit" class="btn-primary w-full" :disabled="connectionStore.isLoading">
          {{ connectionStore.isLoading ? 'Connecting…' : 'Connect' }}
        </button>
      </form>

      <div v-if="connectionStore.isAbsConnected" class="text-sm text-gray-600">
        Connected as <strong>{{ connectionStore.username }}</strong> to
        {{ connectionStore.status?.audiobookshelfUrl }}
      </div>

      <p
        v-if="absError"
        id="abs-error"
        data-test="abs-error"
        role="alert"
        class="mt-2 text-sm text-yoto-red"
      >
        {{ absError }}
      </p>
    </div>

    <!-- Step 2: Yoto -->
    <div class="card">
      <div class="flex items-center justify-between mb-4">
        <h2
          ref="yotoHeading"
          data-test="yoto-heading"
          tabindex="-1"
          class="text-lg font-semibold outline-none"
        >
          2. Connect Yoto
        </h2>
        <span
          v-if="connectionStore.isYotoConnected"
          data-test="yoto-connected"
          class="inline-flex items-center gap-1 text-sm text-yoto-green-dark font-medium"
        >
          <svg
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
          Connected
        </span>
      </div>

      <div
        v-if="connectionStore.isAbsConnected && connectionStore.isYotoConnected"
        class="text-sm text-gray-600"
      >
        Signed in to Yoto.
      </div>

      <div v-else>
        <p
          v-if="!connectionStore.isAbsConnected"
          id="yoto-hint"
          data-test="yoto-hint"
          class="text-sm text-gray-500 mb-4"
        >
          Connect to Audiobookshelf first.
        </p>
        <p v-else class="text-sm text-gray-600 mb-4">
          Authorize AudioYotoShelf to manage your Yoto MYO cards.
        </p>
        <button
          data-test="yoto-connect"
          class="btn-primary w-full"
          :disabled="!connectionStore.isAbsConnected || isOpeningYoto"
          :aria-describedby="connectionStore.isAbsConnected ? undefined : 'yoto-hint'"
          @click="startYotoAuth"
        >
          {{ isOpeningYoto ? 'Opening Yoto…' : 'Authorize with Yoto' }}
        </button>
        <p
          v-if="yotoStartError"
          data-test="yoto-error"
          role="alert"
          class="mt-2 text-sm text-yoto-red"
        >
          {{ yotoStartError }}
        </p>
      </div>
    </div>

    <!-- Continue button -->
    <button
      v-if="connectionStore.isAbsConnected"
      @click="goToLibrary"
      class="btn-primary w-full text-lg py-3"
    >
      {{ connectionStore.isYotoConnected ? 'Go to Library' : 'Continue without Yoto' }}
    </button>
  </div>
</template>
