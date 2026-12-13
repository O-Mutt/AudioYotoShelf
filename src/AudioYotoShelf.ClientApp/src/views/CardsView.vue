<script setup lang="ts">
import { nextTick, onMounted, ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { useConnectionStore } from '@/stores/connectionStore'
import { useToast } from '@/composables/useToast'
import { useConfirm } from '@/composables/useConfirm'
import { cardsApi } from '@/services/api'
import { errorMessage, yotoRefusal } from '@/utils/errors'
import { yotoSignInErrorFromQuery } from '@/utils/yotoSignInError'
import LoadingState from '@/components/common/LoadingState.vue'
import LoadError from '@/components/common/LoadError.vue'
import StatusBadge from '@/components/common/StatusBadge.vue'
import type { YotoCardSummary, YotoCardDetail } from '@/types'

const connectionStore = useConnectionStore()
const route = useRoute()
const router = useRouter()
const toast = useToast()
const { confirm } = useConfirm()

const cards = ref<YotoCardSummary[]>([])
const isLoading = ref(true)
const loadError = ref<string | null>(null)
const yotoSessionExpired = ref(false)
const isOpeningYoto = ref(false)
// Set when Yoto sends the browser back here after a refused sign-in (?yotoError=).
const yotoReturnError = ref<string | null>(null)
const expandedCardId = ref<string | null>(null)
const expandedDetail = ref<YotoCardDetail | null>(null)
const isLoadingDetail = ref(false)
const detailError = ref<string | null>(null)
// Each details request takes a number; a response that is not the latest is dropped, so a slow
// answer for one card never shows under another.
let detailRequest = 0
const headingRef = ref<HTMLHeadingElement | null>(null)

onMounted(async () => {
  const { yoto, yotoError: returned, yotoErrorDetail: detail, ...rest } = route.query
  if (yoto !== undefined || returned !== undefined || detail !== undefined) {
    if (yoto === 'connected') toast.success('Yoto connected')
    yotoReturnError.value = yotoSignInErrorFromQuery(route.query)
    // Drop the result from the address, so a reload does not say it again.
    router.replace({ query: rest })
  }
  await loadCards()
})

// Straight to Yoto and back here, rather than by way of Settings.
async function reconnectYoto() {
  yotoReturnError.value = null
  isOpeningYoto.value = true
  await connectionStore.startYotoAuth('cards')
  // The store stays loading only while the browser is leaving for Yoto; a failure clears it, and
  // then the button must come back.
  isOpeningYoto.value = connectionStore.isLoading
}

async function loadCards() {
  if (!connectionStore.userConnectionId) {
    isLoading.value = false
    return
  }
  isLoading.value = true
  loadError.value = null
  yotoSessionExpired.value = false
  try {
    const { data } = await cardsApi.getCards()
    cards.value = data
    // The server renewed the Yoto session while loading the cards, so the nav's reconnect state is stale.
    if (connectionStore.yotoNeedsReconnect) await connectionStore.refreshStatus()
  } catch (err: unknown) {
    const refusal = yotoRefusal(err)
    if (refusal === 'yoto_not_connected') {
      // Disconnected since the status was loaded, such as from another tab: say so.
      await connectionStore.refreshStatus()
    } else if (refusal === 'yoto_session_expired') {
      yotoSessionExpired.value = true
      // Yoto refused the refresh token just now; the nav and Settings should say so too.
      if (!connectionStore.yotoNeedsReconnect) await connectionStore.refreshStatus()
    } else {
      loadError.value = `Could not load your Yoto cards: ${errorMessage(err)}`
    }
  } finally {
    isLoading.value = false
  }
}

function collapse() {
  detailRequest++
  expandedCardId.value = null
  expandedDetail.value = null
  detailError.value = null
  isLoadingDetail.value = false
}

async function toggleExpand(cardId: string) {
  if (expandedCardId.value === cardId) {
    collapse()
    return
  }
  expandedCardId.value = cardId
  await loadDetail(cardId)
}

async function loadDetail(cardId: string) {
  const request = ++detailRequest
  expandedDetail.value = null
  detailError.value = null
  isLoadingDetail.value = true
  try {
    const { data } = await cardsApi.getCard(cardId)
    if (request !== detailRequest) return
    expandedDetail.value = data
  } catch (err: unknown) {
    if (request !== detailRequest) return
    detailError.value = `Could not load this card's details: ${errorMessage(err)}`
  } finally {
    if (request === detailRequest) isLoadingDetail.value = false
  }
}

/** The name a card goes by everywhere on this screen: the list row and the delete dialog. */
function cardName(card: YotoCardSummary): string {
  return (
    card.title ||
    card.sourceBookTitle ||
    card.metadata?.description ||
    `Card ${card.cardId.slice(0, 8)}`
  )
}

function plural(count: number, word: string): string {
  return `${count} ${word}${count === 1 ? '' : 's'}`
}

async function handleDelete(card: YotoCardSummary) {
  const ok = await confirm({
    title: 'Delete Yoto card',
    message: `Are you sure you want to delete "${cardName(card)}"? This cannot be undone.`,
    confirmText: 'Delete',
    variant: 'danger',
  })
  if (!ok) return

  try {
    await cardsApi.deleteCard(card.cardId)
    const index = cards.value.findIndex((c) => c.cardId === card.cardId)
    // The deleted card's row, and the focused Delete button in it, go away; without this focus
    // drops to <body> and a keyboard user starts again from the top of the page.
    const neighbour = cards.value[index + 1] ?? cards.value[index - 1]
    cards.value = cards.value.filter((c) => c.cardId !== card.cardId)
    if (expandedCardId.value === card.cardId) collapse()
    toast.success('Card deleted')
    await nextTick()
    const target =
      (neighbour && document.getElementById(toggleId(neighbour.cardId))) || headingRef.value
    target?.focus()
  } catch {
    toast.error('Could not delete the card. Try again.')
  }
}

function formatDuration(seconds: number): string {
  const m = Math.floor(seconds / 60)
  const s = Math.floor(seconds % 60)
  return `${m}:${s.toString().padStart(2, '0')}`
}

const detailId = (cardId: string) => `card-detail-${cardId}`
const toggleId = (cardId: string) => `card-toggle-${cardId}`
</script>

<template>
  <div class="space-y-6">
    <div class="flex items-center justify-between">
      <h1
        ref="headingRef"
        tabindex="-1"
        data-test="cards-heading"
        class="text-2xl font-bold text-gray-900 focus:outline-none"
      >
        My Yoto cards
      </h1>
      <span
        v-if="connectionStore.isYotoConnected && !yotoSessionExpired && !isLoading && !loadError"
        data-test="cards-count"
        class="text-sm text-gray-500"
      >
        {{ plural(cards.length, 'card') }}
      </span>
    </div>

    <p
      v-if="yotoReturnError"
      data-test="cards-yoto-error"
      role="alert"
      class="text-sm text-yoto-red"
    >
      {{ yotoReturnError }}
    </p>

    <!-- Not connected -->
    <div v-if="!connectionStore.isYotoConnected" class="text-center py-16">
      <svg
        xmlns="http://www.w3.org/2000/svg"
        class="mx-auto h-16 w-16 text-gray-300"
        fill="none"
        viewBox="0 0 24 24"
        stroke-width="1"
        stroke="currentColor"
        aria-hidden="true"
      >
        <path
          stroke-linecap="round"
          stroke-linejoin="round"
          d="M12 9v3.75m9-.75a9 9 0 11-18 0 9 9 0 0118 0zm-9 3.75h.008v.008H12v-.008z"
        />
      </svg>
      <h2 class="mt-4 text-lg font-medium text-gray-700">Yoto not connected</h2>
      <p class="mt-2 text-sm text-gray-500">
        Connect your Yoto account in Settings to manage your cards.
      </p>
      <router-link
        to="/settings"
        data-test="cards-connect-yoto"
        class="mt-4 inline-block btn-primary text-sm"
        >Connect Yoto</router-link
      >
    </div>

    <!-- Session expired -->
    <div v-else-if="yotoSessionExpired" class="text-center py-16">
      <svg
        xmlns="http://www.w3.org/2000/svg"
        class="mx-auto h-16 w-16 text-yoto-orange"
        fill="none"
        viewBox="0 0 24 24"
        stroke-width="1"
        stroke="currentColor"
        aria-hidden="true"
      >
        <path
          stroke-linecap="round"
          stroke-linejoin="round"
          d="M16.5 10.5V6.75a4.5 4.5 0 10-9 0v3.75m-.75 11.25h10.5a2.25 2.25 0 002.25-2.25v-6.75a2.25 2.25 0 00-2.25-2.25H6.75a2.25 2.25 0 00-2.25 2.25v6.75a2.25 2.25 0 002.25 2.25z"
        />
      </svg>
      <h2 class="mt-4 text-lg font-medium text-gray-700">Yoto session expired</h2>
      <p class="mt-2 text-sm text-gray-500">Sign in to Yoto again to see your cards.</p>
      <button
        type="button"
        data-test="cards-reconnect-yoto"
        class="mt-4 btn-primary text-sm"
        :disabled="isOpeningYoto"
        @click="reconnectYoto"
      >
        {{ isOpeningYoto ? 'Opening Yoto…' : 'Reconnect Yoto' }}
      </button>
      <p
        v-if="connectionStore.error"
        data-test="cards-yoto-start-error"
        role="alert"
        class="mt-3 text-sm text-yoto-red"
      >
        {{ connectionStore.error }}
      </p>
    </div>

    <LoadingState v-else-if="isLoading" label="Loading your Yoto cards…" />

    <LoadError v-else-if="loadError" :message="loadError" @retry="loadCards" />

    <!-- Empty: only after a load that worked and found no cards -->
    <div v-else-if="cards.length === 0" class="text-center py-16" data-test="cards-empty">
      <svg
        xmlns="http://www.w3.org/2000/svg"
        class="mx-auto h-16 w-16 text-gray-300"
        fill="none"
        viewBox="0 0 24 24"
        stroke-width="1"
        stroke="currentColor"
        aria-hidden="true"
      >
        <path
          stroke-linecap="round"
          stroke-linejoin="round"
          d="M2.25 8.25h19.5M2.25 9h19.5m-16.5 5.25h6m-6 2.25h3m-3.75 3h15a2.25 2.25 0 002.25-2.25V6.75A2.25 2.25 0 0019.5 4.5h-15a2.25 2.25 0 00-2.25 2.25v10.5A2.25 2.25 0 004.5 19.5z"
        />
      </svg>
      <h2 class="mt-4 text-lg font-medium text-gray-700">No MYO cards yet</h2>
      <p class="mt-2 text-sm text-gray-500">
        Transfer books from your library to create Yoto cards.
      </p>
      <router-link to="/library" class="mt-4 inline-block btn-primary text-sm"
        >Browse library</router-link
      >
    </div>

    <!-- Cards List -->
    <ul v-else class="space-y-3">
      <li
        v-for="card in cards"
        :key="card.cardId"
        class="card p-0 overflow-hidden"
        data-test="card-row"
      >
        <!-- Card header row: a heading wrapping the disclosure button keeps heading navigation. -->
        <h2>
          <button
            :id="toggleId(card.cardId)"
            type="button"
            data-test="card-toggle"
            :aria-expanded="expandedCardId === card.cardId"
            :aria-controls="detailId(card.cardId)"
            class="w-full p-4 cursor-pointer text-left hover:bg-gray-50 transition-colors motion-reduce:transition-none flex items-center gap-4 focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-yoto-blue"
            @click="toggleExpand(card.cardId)"
          >
            <!-- Cover thumbnail -->
            <span class="block w-12 h-16 rounded bg-gray-100 flex-shrink-0 overflow-hidden">
              <img
                v-if="card.metadata?.cover?.imageL"
                :src="card.metadata.cover.imageL"
                alt=""
                class="w-full h-full object-cover"
              />
              <span v-else class="w-full h-full flex items-center justify-center text-gray-500">
                <svg
                  xmlns="http://www.w3.org/2000/svg"
                  class="h-6 w-6"
                  fill="none"
                  viewBox="0 0 24 24"
                  stroke-width="1.5"
                  stroke="currentColor"
                  aria-hidden="true"
                >
                  <path
                    stroke-linecap="round"
                    stroke-linejoin="round"
                    d="M12 6.042A8.967 8.967 0 006 3.75c-1.052 0-2.062.18-3 .512v14.25A8.987 8.987 0 016 18c2.305 0 4.408.867 6 2.292m0-14.25a8.966 8.966 0 016-2.292c1.052 0 2.062.18 3 .512v14.25A8.987 8.987 0 0018 18a8.967 8.967 0 00-6 2.292m0-14.25v14.25"
                  />
                </svg>
              </span>
            </span>

            <span class="block flex-1 min-w-0">
              <span class="flex items-center gap-2">
                <span class="font-medium text-gray-900 truncate" data-test="card-name">
                  {{ cardName(card) }}
                </span>
                <StatusBadge
                  v-if="card.fromAudioYotoShelf"
                  tone="info"
                  data-test="card-source-badge"
                  class="flex-shrink-0"
                >
                  AudioYotoShelf
                </StatusBadge>
              </span>
              <span
                class="flex flex-wrap items-center gap-x-3 gap-y-1 text-xs font-normal text-gray-500 mt-1"
                data-test="card-meta"
              >
                <span v-if="card.metadata?.author">{{ card.metadata.author }}</span>
                <span v-if="card.chapterCount > 0">{{ plural(card.chapterCount, 'chapter') }}</span>
                <span v-if="card.trackCount > 0">{{ plural(card.trackCount, 'track') }}</span>
                <span v-if="card.metadata?.minAge != null">
                  Ages {{ card.metadata.minAge }}–{{ card.metadata.maxAge ?? '18' }}
                </span>
                <span v-if="card.metadata?.category" class="capitalize">{{
                  card.metadata.category
                }}</span>
              </span>
            </span>

            <!-- Expand arrow -->
            <svg
              xmlns="http://www.w3.org/2000/svg"
              class="h-5 w-5 text-gray-500 transition-transform motion-reduce:transition-none flex-shrink-0"
              :class="{ 'rotate-90': expandedCardId === card.cardId }"
              viewBox="0 0 20 20"
              fill="currentColor"
              aria-hidden="true"
            >
              <path
                fill-rule="evenodd"
                d="M7.21 14.77a.75.75 0 01.02-1.06L11.168 10 7.23 6.29a.75.75 0 111.04-1.08l4.5 4.25a.75.75 0 010 1.08l-4.5 4.25a.75.75 0 01-1.06-.02z"
                clip-rule="evenodd"
              />
            </svg>
          </button>
        </h2>

        <!-- Expanded detail -->
        <Transition
          enter-active-class="transition-all duration-200 ease-out motion-reduce:transition-none"
          leave-active-class="transition-all duration-150 ease-in motion-reduce:transition-none"
          enter-from-class="max-h-0 opacity-0"
          leave-to-class="max-h-0 opacity-0"
        >
          <div
            v-if="expandedCardId === card.cardId"
            :id="detailId(card.cardId)"
            class="border-t border-gray-100 overflow-hidden"
            data-test="card-detail"
          >
            <p v-if="isLoadingDetail" role="status" class="p-6 text-center text-sm text-gray-500">
              Loading details…
            </p>
            <LoadError
              v-else-if="detailError"
              :message="detailError"
              @retry="loadDetail(card.cardId)"
            />
            <div v-else-if="expandedDetail" class="p-4 space-y-3">
              <!-- Chapters -->
              <p
                v-if="!expandedDetail.content?.chapters?.length"
                class="text-sm text-gray-500"
                data-test="no-chapters"
              >
                This card has no chapters.
              </p>
              <div
                v-for="chapter in expandedDetail.content?.chapters ?? []"
                :key="chapter.key"
                class="bg-gray-50 rounded-lg p-3"
              >
                <div class="flex items-center justify-between">
                  <div class="flex items-center gap-2">
                    <!-- 16px pixel art scaled up to 24px; -my-0.5 keeps the 20px row height. -->
                    <img
                      v-if="chapter.display?.icon16x16"
                      :src="chapter.display.icon16x16"
                      data-test="chapter-icon"
                      class="w-6 h-6 -my-0.5 image-pixelated"
                      alt=""
                    />
                    <span class="text-sm font-medium text-gray-800">{{ chapter.title }}</span>
                  </div>
                  <span class="text-xs text-gray-500">{{
                    plural(chapter.tracks?.length ?? 0, 'track')
                  }}</span>
                </div>
                <div v-if="chapter.tracks?.length" class="mt-2 space-y-1 pl-8">
                  <div
                    v-for="track in chapter.tracks"
                    :key="track.key"
                    class="flex items-center justify-between text-xs text-gray-500"
                  >
                    <span class="truncate">{{ track.title }}</span>
                    <span v-if="track.duration" class="flex-shrink-0 ml-2">{{
                      formatDuration(track.duration)
                    }}</span>
                  </div>
                </div>
              </div>

              <!-- Delete button -->
              <div class="pt-2 border-t border-gray-100">
                <button
                  type="button"
                  data-test="delete-card"
                  class="min-h-11 inline-flex items-center px-2 -ml-2 rounded text-sm font-medium text-yoto-red hover:text-yoto-red-dark focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-yoto-blue"
                  @click="handleDelete(card)"
                >
                  Delete card
                </button>
              </div>
            </div>
          </div>
        </Transition>
      </li>
    </ul>
  </div>
</template>

<style scoped>
.image-pixelated {
  image-rendering: pixelated;
}
</style>
