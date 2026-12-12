<script setup lang="ts">
import { nextTick, onMounted, onUnmounted, ref } from 'vue'
import { START_LOCATION, useRouter } from 'vue-router'
import { useConnectionStore } from '@/stores/connectionStore'
import { useToast } from '@/composables/useToast'
import AppNav from '@/components/common/AppNav.vue'
import ToastContainer from '@/components/common/ToastContainer.vue'
import ConfirmDialog from '@/components/common/ConfirmDialog.vue'
import ErrorBoundary from '@/components/common/ErrorBoundary.vue'
import api from '@/services/api'

const router = useRouter()
const connectionStore = useConnectionStore()
const toast = useToast()
const mainEl = ref<HTMLElement | null>(null)

/** Moves focus to the page heading, so a screen reader announces the new page. */
function focusMain() {
  const main = mainEl.value
  if (!main) return
  const heading = main.querySelector<HTMLElement>('h1')
  if (heading) {
    // A heading is not focusable by default; -1 lets a script focus it without adding a tab stop.
    if (!heading.hasAttribute('tabindex')) heading.setAttribute('tabindex', '-1')
    heading.focus()
  } else {
    main.focus()
  }
}

// On the first load focus stays at the top of the document, where the skip link is the first stop.
// A change of query or hash only (a filter or a search box) is the same page, so focus stays put.
const removeAfterEach = router.afterEach(async (to, from, failure) => {
  if (failure || from === START_LOCATION || to.path === from.path) return
  await nextTick()
  focusMain()
})
onUnmounted(removeAfterEach)

// Phase 7: Global Axios error interceptor
api.interceptors.response.use(
  (response) => response,
  (error) => {
    const url: string = error.config?.url ?? ''
    // The startup /auth/status probe 401s simply when not logged in — handle silently (no toast/
    // redirect). A 403 is an authorization failure (e.g. a non-admin endpoint), not a dead
    // session, so it must NOT log the user out.
    const isStatusProbe = url.includes('/auth/status')
    if (error.response?.status === 401 && !isStatusProbe) {
      connectionStore.logout()
      router.push('/setup')
      toast.error('Session expired. Please reconnect.')
    } else if (error.response?.status >= 500 && !error.config?.silentErrors) {
      toast.error('Server error. Please try again later.')
    }
    return Promise.reject(error)
  },
)

onMounted(async () => {
  // Identity lives in the http-only cookie; probe the server to restore the session.
  if (!connectionStore.status) {
    await connectionStore.loadStatus()
  }
  // Wait for the first navigation: until it settles there is no current route to compare with.
  // Already on setup means already where they are headed; pushing again would drop the query,
  // and with it the reason the server sent them back (?sso=expired).
  await router.isReady()
  const isOnSetup = router.currentRoute.value.name === 'setup'
  if (!connectionStore.isAbsConnected && !isOnSetup) {
    router.push('/setup')
  }
})
</script>

<template>
  <div class="min-h-screen bg-gray-50">
    <a
      href="#main"
      class="sr-only focus:not-sr-only focus:fixed focus:top-2 focus:left-2 focus:z-50 focus:inline-flex focus:items-center focus:min-h-11 focus:px-4 focus:rounded-lg focus:bg-white focus:text-yoto-blue focus:font-medium focus:shadow-lg focus:outline-2 focus:outline-yoto-blue"
      @click.prevent="focusMain"
    >
      Skip to content
    </a>
    <AppNav v-if="connectionStore.isAbsConnected" />
    <main
      id="main"
      ref="mainEl"
      tabindex="-1"
      class="max-w-7xl mx-auto px-4 sm:px-6 lg:px-8 py-6 focus:outline-none"
    >
      <ErrorBoundary>
        <router-view />
      </ErrorBoundary>
    </main>
    <ToastContainer />
    <ConfirmDialog />
  </div>
</template>
