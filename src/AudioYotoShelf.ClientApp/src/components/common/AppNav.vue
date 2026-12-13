<script setup lang="ts">
import { computed, onMounted, onUnmounted, ref, watch } from 'vue'
import { useConnectionStore } from '@/stores/connectionStore'
import { RouterLink, useRoute, useRouter } from 'vue-router'

const connectionStore = useConnectionStore()
const router = useRouter()
const route = useRoute()

const menuOpen = ref(false)
const menuId = 'app-nav-menu'
const menuButton = ref<HTMLButtonElement | null>(null)

function onKeydown(event: KeyboardEvent) {
  if (event.key !== 'Escape' || !menuOpen.value) return
  menuOpen.value = false
  menuButton.value?.focus()
}
onMounted(() => document.addEventListener('keydown', onKeydown))
onUnmounted(() => document.removeEventListener('keydown', onKeydown))

function logout() {
  menuOpen.value = false
  connectionStore.logout()
  router.push('/setup')
}

watch(
  () => route.fullPath,
  () => {
    menuOpen.value = false
  },
)

const links = computed(() =>
  [
    { to: '/library', label: 'Library', show: true },
    { to: '/transfers', label: 'Transfers', show: true },
    { to: '/cards', label: 'My Cards', show: connectionStore.isYotoConnected },
    { to: '/admin', label: 'Admin', show: connectionStore.isAdmin },
  ].filter((link) => link.show && connectionStore.isAbsConnected),
)

const statusDot = computed(() => {
  if (connectionStore.yotoNeedsReconnect) return 'bg-yoto-orange'
  if (connectionStore.isFullyConnected) return 'bg-yoto-green'
  if (connectionStore.isAbsConnected) return 'bg-yoto-orange'
  return 'bg-yoto-red'
})

const statusText = computed(() => {
  if (connectionStore.yotoNeedsReconnect) return 'Reconnect Yoto'
  if (connectionStore.isFullyConnected) return 'Connected'
  if (connectionStore.isAbsConnected) return 'Yoto not connected'
  return 'Not connected'
})

// Motion that never stops pulls the eye on every page, so the dot pings only when the person must act.
const statusNeedsAction = computed(
  () => connectionStore.yotoNeedsReconnect || !connectionStore.isAbsConnected,
)
</script>

<template>
  <nav class="bg-white shadow-sm border-b border-gray-100">
    <div class="max-w-7xl mx-auto px-4 sm:px-6 lg:px-8">
      <div class="flex items-center justify-between h-16">
        <div class="flex items-center space-x-8">
          <router-link
            to="/"
            class="text-xl font-bold text-yoto-blue rounded focus-visible:outline-2 focus-visible:outline-yoto-blue"
          >
            AudioYotoShelf
          </router-link>

          <router-link
            v-for="link in links"
            :key="link.to"
            :to="link.to"
            class="hidden md:inline-flex items-center h-16 border-y-2 border-transparent text-gray-600 hover:text-gray-900 font-medium aria-[current=page]:border-b-yoto-blue aria-[current=page]:text-yoto-blue focus-visible:outline-2 focus-visible:outline-yoto-blue"
          >
            {{ link.label }}
          </router-link>
        </div>

        <div class="flex items-center space-x-4">
          <!-- Only a reconnect has a fix the person can go to; every other status is plain text.
               On a phone only the dot shows, so the link keeps a 44px target and the sr-only
               words as its name. -->
          <component
            :is="connectionStore.yotoNeedsReconnect ? RouterLink : 'div'"
            v-bind="connectionStore.yotoNeedsReconnect ? { to: '/settings' } : {}"
            data-test="nav-status"
            class="flex items-center space-x-2 text-sm text-gray-500"
            :class="
              connectionStore.yotoNeedsReconnect &&
              'min-h-11 min-w-11 justify-center rounded-lg hover:text-gray-900 focus-visible:outline-2 focus-visible:outline-yoto-blue'
            "
          >
            <span class="relative flex h-2.5 w-2.5" aria-hidden="true">
              <span
                v-if="statusNeedsAction"
                data-test="status-ping"
                class="animate-ping motion-reduce:animate-none absolute inline-flex h-full w-full rounded-full opacity-75"
                :class="statusDot"
              />
              <span
                data-test="status-dot"
                class="relative inline-flex rounded-full h-2.5 w-2.5"
                :class="statusDot"
              />
            </span>
            <span
              class="sr-only sm:not-sr-only"
              :class="connectionStore.yotoNeedsReconnect && 'underline underline-offset-4'"
              >{{ statusText }}</span
            >
          </component>

          <span v-if="connectionStore.username" class="hidden md:inline text-sm text-gray-600">
            {{ connectionStore.username }}
          </span>

          <router-link
            to="/settings"
            aria-label="Settings"
            class="hidden md:inline-flex p-2 -my-2 rounded-lg text-gray-500 hover:text-gray-700 aria-[current=page]:text-yoto-blue focus-visible:outline-2 focus-visible:outline-yoto-blue"
          >
            <svg
              aria-hidden="true"
              class="w-5 h-5"
              fill="none"
              stroke="currentColor"
              viewBox="0 0 24 24"
            >
              <path
                stroke-linecap="round"
                stroke-linejoin="round"
                stroke-width="2"
                d="M10.325 4.317c.426-1.756 2.924-1.756 3.35 0a1.724 1.724 0 002.573 1.066c1.543-.94 3.31.826 2.37 2.37a1.724 1.724 0 001.066 2.573c1.756.426 1.756 2.924 0 3.35a1.724 1.724 0 00-1.066 2.573c.94 1.543-.826 3.31-2.37 2.37a1.724 1.724 0 00-2.573 1.066c-.426 1.756-2.924 1.756-3.35 0a1.724 1.724 0 00-2.573-1.066c-1.543.94-3.31-.826-2.37-2.37a1.724 1.724 0 00-1.066-2.573c-1.756-.426-1.756-2.924 0-3.35a1.724 1.724 0 001.066-2.573c-.94-1.543.826-3.31 2.37-2.37.996.608 2.296.07 2.572-1.065z"
              />
              <path
                stroke-linecap="round"
                stroke-linejoin="round"
                stroke-width="2"
                d="M15 12a3 3 0 11-6 0 3 3 0 016 0z"
              />
            </svg>
          </router-link>

          <button
            v-if="connectionStore.isAbsConnected"
            type="button"
            @click="logout"
            class="hidden md:inline-flex items-center min-h-11 px-2 rounded-lg text-sm text-gray-500 hover:text-gray-900 focus-visible:outline-2 focus-visible:outline-yoto-blue"
          >
            Log out
          </button>

          <button
            type="button"
            ref="menuButton"
            class="md:hidden -mr-2 p-2.5 rounded-lg text-gray-600 hover:text-gray-900 hover:bg-gray-100 focus-visible:outline-2 focus-visible:outline-yoto-blue"
            :aria-expanded="menuOpen"
            :aria-controls="menuId"
            aria-label="Menu"
            @click="menuOpen = !menuOpen"
          >
            <svg
              aria-hidden="true"
              class="w-6 h-6"
              fill="none"
              stroke="currentColor"
              viewBox="0 0 24 24"
            >
              <path
                v-if="menuOpen"
                stroke-linecap="round"
                stroke-linejoin="round"
                stroke-width="2"
                d="M6 18L18 6M6 6l12 12"
              />
              <path
                v-else
                stroke-linecap="round"
                stroke-linejoin="round"
                stroke-width="2"
                d="M4 6h16M4 12h16M4 18h16"
              />
            </svg>
          </button>
        </div>
      </div>
    </div>

    <div
      v-show="menuOpen"
      :id="menuId"
      class="md:hidden border-t border-gray-100 px-4 py-3 space-y-1"
    >
      <router-link
        v-for="link in links"
        :key="link.to"
        :to="link.to"
        class="flex items-center min-h-11 rounded-lg px-3 py-2 text-gray-600 hover:text-gray-900 hover:bg-gray-50 font-medium aria-[current=page]:bg-yoto-blue/10 aria-[current=page]:text-yoto-blue focus-visible:outline-2 focus-visible:outline-yoto-blue"
      >
        {{ link.label }}
      </router-link>
      <router-link
        to="/settings"
        class="flex items-center min-h-11 rounded-lg px-3 py-2 text-gray-600 hover:text-gray-900 hover:bg-gray-50 font-medium aria-[current=page]:bg-yoto-blue/10 aria-[current=page]:text-yoto-blue focus-visible:outline-2 focus-visible:outline-yoto-blue"
      >
        Settings
      </router-link>
      <div class="flex items-center justify-between border-t border-gray-100 mt-2 pt-3 px-3">
        <span v-if="connectionStore.username" class="text-sm text-gray-600">
          {{ connectionStore.username }}
        </span>
        <button
          v-if="connectionStore.isAbsConnected"
          type="button"
          @click="logout"
          class="ml-auto inline-flex items-center min-h-11 px-2 rounded-lg text-sm text-gray-500 hover:text-gray-900 focus-visible:outline-2 focus-visible:outline-yoto-blue"
        >
          Log out
        </button>
      </div>
    </div>
  </nav>
</template>
