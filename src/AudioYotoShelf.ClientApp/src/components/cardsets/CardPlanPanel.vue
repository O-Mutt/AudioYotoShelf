<script setup lang="ts">
import { computed, onBeforeUnmount, watch } from 'vue'
import { useCardSetStore } from '@/stores/cardSetStore'
import { useConnectionStore } from '@/stores/connectionStore'
import { useConfirm } from '@/composables/useConfirm'
import StatusBadge, { type StatusBadgeTone } from '@/components/common/StatusBadge.vue'
import type { CardSetBook, CardSetCard, PackingMode } from '@/types'

export interface SeriesBookOption {
  id: string
  title: string
  sequence: string | null
}

const props = defineProps<{
  seriesId: string
  libraryId: string
  /** Every book of the series, so excluded ones can be put back. */
  seriesBooks: SeriesBookOption[]
}>()

const store = useCardSetStore()
const connectionStore = useConnectionStore()
const { confirm } = useConfirm()

watch(
  () => [props.seriesId, props.libraryId] as const,
  ([series, library]) => store.load(series, library),
  { immediate: true },
)
onBeforeUnmount(() => store.stopPolling())

const MIB = 1024 * 1024
const modes: PackingMode[] = ['Balance', 'Fill']
const modeDescriptions: Record<PackingMode, string> = {
  Balance: 'Fewest cards, evenly filled',
  Fill: 'Fewest cards, each filled before the next',
}

/** Books sharing a sequence number are usually two editions of one book. */
const duplicateSequences = computed(() => {
  const counts = new Map<string, number>()
  for (const b of props.seriesBooks) {
    if (b.sequence) counts.set(b.sequence, (counts.get(b.sequence) ?? 0) + 1)
  }
  return new Set([...counts].filter(([, n]) => n > 1).map(([seq]) => seq))
})

/** Per split book: its chapters, with the part each one is on. */
const splitBooks = computed(() =>
  store.books
    .map((book, bookIndex) => ({ book, bookIndex }))
    .filter(({ book }) => book.split && book.chapters)
    .map(({ book, bookIndex }) => {
      const parts = store.cards.filter(
        (c) => c.firstBookIndex === bookIndex && c.partNumber != null,
      )
      const total = book.chapters!.reduce((sum, c) => sum + c.durationSeconds, 0) || 1
      const chapters = book.chapters!.map((chapter) => ({
        ...chapter,
        widthPercent: (chapter.durationSeconds / total) * 100,
        part:
          parts.find(
            (p) => chapter.index >= p.firstChapterIndex! && chapter.index <= p.lastChapterIndex!,
          )?.partNumber ?? 0,
      }))
      return { book, chapters, label: partsLabel(chapters) }
    }),
)

/** The split bar in words, because the bar shows each part only by colour. */
function partsLabel(chapters: { index: number; part: number }[]): string {
  const ranges: { part: number; first: number; last: number }[] = []
  for (const { index, part } of chapters) {
    const current = ranges[ranges.length - 1]
    if (current && current.part === part) current.last = index
    else ranges.push({ part, first: index, last: index })
  }
  return ranges
    .map(({ part, first, last }) => {
      const chapterText =
        first === last ? `chapter ${first + 1}` : `chapters ${first + 1} to ${last + 1}`
      return part ? `Part ${part}: ${chapterText}.` : `Not on a card: ${chapterText}.`
    })
    .join(' ')
}

/** Names the break a move button shifts, so each button makes sense on its own. */
function moveLabel(index: number, unit: 'book' | 'chapter', direction: -1 | 1): string {
  const where = unit === 'book' ? 'break' : 'split'
  return `Move the ${where} between card ${index} and card ${index + 1} one ${unit} ${
    direction < 0 ? 'earlier' : 'later'
  }`
}

function booksOn(card: CardSetCard): CardSetBook[] {
  return store.books.slice(card.firstBookIndex, card.lastBookIndex + 1)
}

function mib(bytes: number) {
  return Math.round(bytes / MIB)
}

function fullPercent(card: CardSetCard) {
  return Math.min(100, (card.capacity.bytes / card.capacity.maxBytes) * 100)
}

function formatDuration(seconds: number) {
  const h = Math.floor(seconds / 3600)
  const m = Math.floor((seconds % 3600) / 60)
  return h > 0 ? `${h}h ${m}m` : `${m}m`
}

function statusLabel(card: CardSetCard) {
  switch (card.status) {
    case 'Transferred':
      return 'On Yoto'
    case 'Transferring':
      return 'Sending…'
    case 'Queued':
      return 'Queued'
    case 'Failed':
      return 'Failed'
    default:
      return store.isSaved ? 'Not sent' : null
  }
}

function statusTone(card: CardSetCard): StatusBadgeTone {
  switch (card.status) {
    case 'Transferred':
      return 'success'
    case 'Transferring':
    case 'Queued':
      return 'info'
    case 'Failed':
      return 'danger'
    default:
      return 'neutral'
  }
}

function rename(card: CardSetCard, event: Event) {
  const name = (event.target as HTMLInputElement).value
  if (card.playlistId && name.trim() && name.trim() !== card.title)
    store.renameCard(card.playlistId, name)
}

const isBoundaryOfSplit = (index: number) =>
  store.cards[index]?.partNumber != null &&
  store.cards[index - 1]?.partNumber != null &&
  store.cards[index]!.firstBookIndex === store.cards[index - 1]!.firstBookIndex

async function deleteSet() {
  const ok = await confirm({
    title: 'Delete card set?',
    message:
      'The cards stay as playlists and nothing on Yoto changes. You can plan the series again afterwards.',
    confirmText: 'Delete set',
    variant: 'danger',
  })
  if (ok) await store.removeSet()
}
</script>

<template>
  <section class="card p-5 space-y-4" data-testid="card-plan">
    <div class="flex flex-wrap items-center justify-between gap-3">
      <div>
        <h2 class="text-xl font-semibold text-gray-900">Card plan</h2>
        <p v-if="store.cards.length" class="text-sm text-gray-500">
          {{ store.cards.length }} {{ store.cards.length === 1 ? 'card' : 'cards' }}
          <template v-if="store.cardSet">
            · {{ store.cards.filter((c) => c.status === 'Transferred').length }} on Yoto
          </template>
        </p>
      </div>
      <div
        class="inline-flex rounded-lg border border-gray-200 p-0.5"
        role="group"
        aria-label="Packing"
      >
        <button
          v-for="m in modes"
          :key="m"
          type="button"
          :data-testid="`mode-${m}`"
          :aria-pressed="store.mode === m"
          :disabled="store.isSaving"
          class="min-h-11 sm:min-h-8 px-3 py-1 text-sm rounded-md focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-yoto-blue"
          :class="store.mode === m ? 'bg-yoto-blue text-white' : 'text-gray-600 hover:bg-gray-100'"
          @click="store.setMode(m)"
        >
          {{ m }}
        </button>
      </div>
    </div>
    <p class="-mt-2 text-xs text-gray-500 sm:text-right" data-testid="mode-description">
      {{ store.mode }}: {{ modeDescriptions[store.mode] }}
    </p>

    <p v-if="store.isLoading" role="status" class="text-sm text-gray-500">Planning cards…</p>

    <p v-if="store.error" class="text-sm text-yoto-red" role="alert" data-testid="card-plan-error">
      {{ store.error }}
    </p>
    <ul v-if="store.messages.length" class="text-sm text-amber-700 list-disc pl-5">
      <li v-for="message in store.messages" :key="message">{{ message }}</li>
    </ul>

    <div
      v-if="store.isSaved && store.newBooks.length"
      class="flex flex-wrap items-center justify-between gap-3 rounded-lg bg-amber-50 border border-amber-200 p-3"
      data-testid="new-books"
    >
      <p class="text-sm text-amber-800">
        {{ store.newBooks.length }} new {{ store.newBooks.length === 1 ? 'book' : 'books' }} since
        these cards were made:
        {{
          store.newBooks
            .map((b) => (b.sequence != null ? `#${b.sequence} ` : '') + b.title)
            .join(', ')
        }}
      </p>
      <button
        type="button"
        class="btn-primary min-h-11 text-sm"
        data-testid="add-new-books"
        :disabled="store.isSaving"
        @click="store.addNewBooks()"
      >
        Add to cards
      </button>
    </div>

    <!-- Card tiles, with the break between each pair -->
    <ol class="space-y-2">
      <template v-for="(card, index) in store.cards" :key="card.playlistId ?? index">
        <li
          v-if="index > 0"
          class="flex items-center justify-center gap-2 text-xs text-gray-500"
          :data-testid="`break-${index}`"
        >
          <template v-if="isBoundaryOfSplit(index)">
            <button
              type="button"
              class="min-h-11 sm:min-h-8 px-2 py-0.5 rounded border border-gray-200 disabled:opacity-40 focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-yoto-blue"
              :data-testid="`split-${index}-earlier`"
              :aria-label="moveLabel(index, 'chapter', -1)"
              :disabled="!store.canMoveSplit(index, -1)"
              @click="store.moveSplit(index, -1)"
            >
              <span aria-hidden="true">◀</span> One chapter earlier
            </button>
            <span>split</span>
            <button
              type="button"
              class="min-h-11 sm:min-h-8 px-2 py-0.5 rounded border border-gray-200 disabled:opacity-40 focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-yoto-blue"
              :data-testid="`split-${index}-later`"
              :aria-label="moveLabel(index, 'chapter', 1)"
              :disabled="!store.canMoveSplit(index, 1)"
              @click="store.moveSplit(index, 1)"
            >
              One chapter later <span aria-hidden="true">▶</span>
            </button>
          </template>
          <template
            v-else-if="card.partNumber == null && store.cards[index - 1]?.partNumber == null"
          >
            <button
              type="button"
              class="min-h-11 sm:min-h-8 px-2 py-0.5 rounded border border-gray-200 disabled:opacity-40 focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-yoto-blue"
              :data-testid="`break-${index}-earlier`"
              :aria-label="moveLabel(index, 'book', -1)"
              :disabled="!store.canMoveBreak(index, -1)"
              @click="store.moveBreak(index, -1)"
            >
              <span aria-hidden="true">◀</span> One book earlier
            </button>
            <span>break</span>
            <button
              type="button"
              class="min-h-11 sm:min-h-8 px-2 py-0.5 rounded border border-gray-200 disabled:opacity-40 focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-yoto-blue"
              :data-testid="`break-${index}-later`"
              :aria-label="moveLabel(index, 'book', 1)"
              :disabled="!store.canMoveBreak(index, 1)"
              @click="store.moveBreak(index, 1)"
            >
              One book later <span aria-hidden="true">▶</span>
            </button>
          </template>
        </li>

        <li
          class="rounded-xl border p-4"
          :class="
            card.capacity.withinLimits ? 'border-gray-200' : 'border-yoto-red/40 bg-yoto-red/5'
          "
          :data-testid="`card-${index}`"
        >
          <div class="flex items-start justify-between gap-3">
            <div class="min-w-0 flex-1">
              <p class="text-xs uppercase tracking-wide text-gray-500">
                Card {{ index + 1 }} of {{ store.cards.length }}
              </p>
              <input
                v-if="store.isSaved && !card.locked && card.playlistId"
                :value="card.title"
                class="w-full font-medium text-gray-900 bg-transparent border-b border-gray-200 hover:border-gray-400 focus:border-yoto-blue focus:outline-none"
                :aria-label="`Card ${index + 1} title`"
                @change="rename(card, $event)"
              />
              <p v-else class="font-medium text-gray-900 truncate">{{ card.title }}</p>
            </div>
            <StatusBadge
              v-if="statusLabel(card)"
              :tone="statusTone(card)"
              class="shrink-0"
              :data-testid="`card-${index}-status`"
            >
              {{ statusLabel(card) }}
            </StatusBadge>
          </div>

          <div class="mt-3 h-2 rounded-full bg-gray-100 overflow-hidden" aria-hidden="true">
            <div
              class="h-full rounded-full"
              :class="card.capacity.withinLimits ? 'bg-yoto-blue' : 'bg-yoto-red'"
              :style="{ width: `${fullPercent(card)}%` }"
            />
          </div>
          <p class="mt-1 text-xs text-gray-500" :data-testid="`card-${index}-capacity`">
            <span v-if="!card.capacity.withinLimits" class="font-medium text-yoto-red"
              >Over the card limit ·
            </span>
            ≈ {{ mib(card.capacity.bytes) }} MB of {{ mib(card.capacity.maxBytes) }} MB ·
            {{ card.capacity.tracks }} tracks · {{ formatDuration(card.capacity.durationSeconds) }}
            <template v-if="card.partNumber != null">
              · chapters {{ card.firstChapterIndex! + 1 }}–{{ card.lastChapterIndex! + 1 }}
            </template>
          </p>

          <ul class="mt-2 text-sm text-gray-700 space-y-0.5">
            <li v-for="book in booksOn(card)" :key="book.absLibraryItemId" class="truncate">
              <span v-if="book.sequence != null" class="text-gray-500">#{{ book.sequence }}</span>
              {{ book.title }}
            </li>
          </ul>

          <p v-if="card.errorMessage" class="mt-2 text-xs text-yoto-red">{{ card.errorMessage }}</p>
          <button
            v-if="card.status === 'Failed' && card.playlistId"
            type="button"
            class="btn-secondary mt-2 min-h-11 text-sm"
            :disabled="store.isSaving"
            @click="store.send([card.playlistId])"
          >
            Retry this card
          </button>
        </li>
      </template>
    </ol>

    <!-- Split editor: where each split book's chapters fall -->
    <div v-for="split in splitBooks" :key="split.book.absLibraryItemId" class="space-y-1">
      <p class="text-sm font-medium text-gray-700">{{ split.book.title }}: chapters by card</p>
      <div
        class="flex h-6 rounded overflow-hidden border border-gray-200"
        role="img"
        :aria-label="split.label"
        :data-testid="`split-bar-${split.book.absLibraryItemId}`"
      >
        <div
          v-for="chapter in split.chapters"
          :key="chapter.index"
          class="h-full border-r border-white/60 last:border-r-0"
          :class="chapter.part % 2 === 1 ? 'bg-yoto-blue/70' : 'bg-yoto-orange/70'"
          :style="{ width: `${chapter.widthPercent}%` }"
          :title="`${chapter.title} · part ${chapter.part}`"
        />
      </div>
      <p class="text-xs text-gray-500">
        Move a split with the chapter buttons between its cards; splits only fall between chapters.
      </p>
    </div>

    <!-- Books in or out of the plan -->
    <details class="group text-sm" :open="store.unsplittable.length > 0">
      <!-- display:flex drops the browser's disclosure marker, so the chevron stands in for it. -->
      <summary
        class="min-h-11 flex items-center gap-1 cursor-pointer list-none text-gray-600 hover:text-gray-900 rounded [&::-webkit-details-marker]:hidden focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-yoto-blue"
        data-testid="plan-books-toggle"
      >
        <svg
          xmlns="http://www.w3.org/2000/svg"
          class="h-4 w-4 shrink-0 transition-transform motion-reduce:transition-none group-open:rotate-90"
          viewBox="0 0 20 20"
          fill="currentColor"
          aria-hidden="true"
          data-testid="plan-books-marker"
        >
          <path
            fill-rule="evenodd"
            d="M7.21 14.77a.75.75 0 01.02-1.06L11.168 10 7.23 6.29a.75.75 0 111.04-1.08l4.5 4.25a.75.75 0 010 1.08l-4.5 4.25a.75.75 0 01-1.06-.02z"
            clip-rule="evenodd"
          />
        </svg>
        Books in the plan
      </summary>
      <ul class="mt-1">
        <li
          v-for="book in seriesBooks"
          :key="book.id"
          class="min-h-11 flex items-center"
          :data-testid="`plan-book-${book.id}`"
        >
          <input
            :id="`include-${book.id}`"
            type="checkbox"
            class="h-5 w-5 shrink-0 accent-yoto-blue"
            :checked="!store.excluded.includes(book.id)"
            :disabled="store.isSaving"
            @change="store.toggleExcluded(book.id)"
          />
          <label
            :for="`include-${book.id}`"
            class="flex-1 self-stretch flex flex-wrap items-center gap-x-1 py-2 pl-3 pr-2 cursor-pointer text-gray-700"
          >
            <span v-if="book.sequence" class="text-gray-500">#{{ book.sequence }}</span>
            {{ book.title }}
          </label>
          <span
            v-if="book.sequence && duplicateSequences.has(book.sequence)"
            class="text-xs text-amber-700"
          >
            duplicate?
          </span>
          <span
            v-if="store.unsplittable.includes(book.id)"
            class="text-xs text-yoto-red"
            :data-testid="`unsplittable-${book.id}`"
          >
            a chapter is longer than one card; leave it out to make the cards
          </span>
        </li>
      </ul>
    </details>

    <div class="flex flex-wrap items-center gap-3 pt-2 border-t border-gray-100">
      <button
        v-if="!store.isSaved"
        type="button"
        class="btn-primary min-h-11"
        data-testid="make-cards"
        :disabled="
          !store.cards.length ||
          !store.withinLimits ||
          store.unsplittable.length > 0 ||
          store.isSaving ||
          !connectionStore.isYotoConnected
        "
        @click="store.makeCards()"
      >
        {{
          store.isSaving
            ? 'Making cards…'
            : `Make ${store.cards.length} ${store.cards.length === 1 ? 'card' : 'cards'}`
        }}
      </button>
      <template v-else>
        <button
          type="button"
          class="btn-primary min-h-11"
          data-testid="send-cards"
          :disabled="
            !store.unsentCards.length ||
            store.isSending ||
            store.isSaving ||
            !connectionStore.isYotoConnected
          "
          @click="store.send()"
        >
          {{
            store.isSending
              ? 'Sending…'
              : store.unsentCards.length
                ? `Send ${store.unsentCards.length} ${store.unsentCards.length === 1 ? 'card' : 'cards'}`
                : 'All cards on Yoto'
          }}
        </button>
        <button
          type="button"
          class="btn-secondary min-h-11"
          :disabled="store.isSaving"
          @click="deleteSet"
        >
          Delete set
        </button>
      </template>
      <slot name="secondary-actions" />
    </div>
    <!-- Also explains the disabled buttons a page puts in the secondary-actions slot. -->
    <p
      v-if="!connectionStore.isYotoConnected"
      id="connect-yoto-hint"
      class="-mt-2 text-sm text-gray-500"
      data-testid="connect-yoto-hint"
    >
      <router-link
        to="/settings"
        class="font-medium text-yoto-blue underline hover:text-yoto-blue-dark focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-yoto-blue"
        >Connect Yoto in Settings</router-link
      >
      to make cards or send books.
    </p>
  </section>
</template>
