<script setup lang="ts">
import { computed, nextTick, ref, useId } from 'vue'
import type { TrackLiveState, TrackMappingResponse, TransferStatus } from '@/types'
import {
  deriveTrackRows,
  summariseTrackRows,
  type TrackRow,
  type TrackRowState,
} from '@/utils/trackStates'
import { iconSourceLabel, sharedIconText, summariseIcons } from '@/utils/trackIcons'

const props = defineProps<{
  status: TransferStatus
  tracks: TrackMappingResponse[]
  /** The latest live word on each track, by track id. */
  live: Record<string, TrackLiveState>
}>()

type Tone = 'done' | 'active' | 'idle' | 'stopped'

const STATE_TONE: Record<TrackRowState, Tone> = {
  done: 'done',
  reused: 'done',
  skipped: 'idle',
  downloading: 'active',
  uploading: 'active',
  transcoding: 'active',
  working: 'active',
  waiting: 'idle',
  notStarted: 'idle',
  stopped: 'stopped',
}

const STATE_LABEL: Record<TrackRowState, string> = {
  done: 'On Yoto',
  reused: 'Already on Yoto',
  skipped: 'Skipped, not on the card',
  downloading: 'Fetching from Audiobookshelf',
  uploading: 'Sending to Yoto',
  transcoding: 'Yoto is processing',
  working: 'In progress',
  waiting: 'Waiting',
  notStarted: 'Not started',
  stopped: 'Stopped here',
}

// Text tints chosen to stay above 4.5:1 on the white card: the app's blue and red tokens.
const TONE_TEXT: Record<Tone, string> = {
  done: 'text-yoto-green-dark',
  active: 'text-yoto-blue-dark',
  idle: 'text-gray-500',
  stopped: 'text-yoto-red',
}

const isOpen = ref(false)
const listId = useId()
const listElement = ref<HTMLElement | null>(null)

const rows = computed(() => deriveTrackRows(props.status, props.tracks, props.live))
const summary = computed(() => summariseTrackRows(rows.value))
const iconSummary = computed(() => summariseIcons(props.tracks, props.status))
const sharedIcon = computed(() =>
  sharedIconText(iconSummary.value.tracksWithIcon, iconSummary.value.distinctIcons),
)

// Icons are made after the audio is uploaded, so while a transfer runs a missing one is not final.
const noIconText = computed(() =>
  ['Completed', 'Failed', 'Cancelled'].includes(props.status) ? 'No icon' : 'No icon yet',
)

const tracksById = computed(() => new Map(props.tracks.map((t) => [t.id, t])))
// An icon URL can be stored and still fail to load, so a broken picture shows the box and "no preview".
const brokenIcons = ref(new Set<string>())

/** `url` is null when the icon has no picture to show: none stored, or it failed to load. */
function iconOf(row: TrackRow): { url: string | null; label: string } | null {
  const track = tracksById.value.get(row.id)
  if (!track?.iconSource) return null
  const broken = brokenIcons.value.has(row.id)
  return { url: broken ? null : (track.iconUrl ?? null), label: iconSourceLabel(track.iconSource) }
}

function iconText(row: TrackRow): string {
  const icon = iconOf(row)
  if (!icon) return noIconText.value
  return icon.url ? `Icon: ${icon.label}` : `Icon: ${icon.label} (no preview)`
}

function markBroken(row: TrackRow) {
  brokenIcons.value = new Set(brokenIcons.value).add(row.id)
}

function labelFor(row: TrackRow): string {
  if (row.state === 'transcoding' && row.percent !== null) {
    return `${STATE_LABEL.transcoding} · ${row.percent}%`
  }
  return STATE_LABEL[row.state]
}

async function toggle() {
  isOpen.value = !isOpen.value
  if (!isOpen.value) return
  // A long book opens with the track being worked on in view, not the top of the list.
  await nextTick()
  listElement.value?.querySelector('[aria-current="step"]')?.scrollIntoView?.({ block: 'center' })
}
</script>

<template>
  <!-- Capped so a wide desktop card does not stretch each track's bar across the whole screen. -->
  <div v-if="rows.length > 0" class="max-w-2xl">
    <p v-if="sharedIcon" data-test="shared-icon" class="text-xs text-gray-600">{{ sharedIcon }}</p>
    <p v-if="iconSummary.notMade" data-test="icons-not-made" class="text-xs text-gray-600">
      {{ iconSummary.notMade }}
    </p>
    <button
      type="button"
      data-test="tracks-toggle"
      :aria-expanded="isOpen"
      :aria-controls="listId"
      class="flex min-h-11 w-full items-center justify-between gap-2 rounded text-left text-xs text-gray-600 focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-yoto-blue"
      @click="toggle"
    >
      <span>{{ summary }}</span>
      <span class="flex flex-shrink-0 items-center gap-1 text-gray-500">
        {{ isOpen ? 'Hide tracks' : 'Show tracks' }}
        <!-- The same chevron as a card set's and My Yoto Cards': it points right and turns down. -->
        <svg
          xmlns="http://www.w3.org/2000/svg"
          data-test="tracks-chevron"
          class="h-5 w-5 text-gray-500 transition-transform motion-reduce:transition-none flex-shrink-0"
          :class="{ 'rotate-90': isOpen }"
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
      </span>
    </button>

    <ol
      v-if="isOpen"
      :id="listId"
      ref="listElement"
      aria-label="Track progress"
      class="divide-y divide-gray-100"
    >
      <li
        v-for="row in rows"
        :key="row.id"
        data-test="track-row"
        :aria-current="row.isCurrent ? 'step' : undefined"
        class="flex gap-3 py-2"
      >
        <span
          class="mt-0.5 flex-shrink-0"
          :class="TONE_TEXT[STATE_TONE[row.state]]"
          aria-hidden="true"
        >
          <svg
            class="h-4 w-4"
            xmlns="http://www.w3.org/2000/svg"
            viewBox="0 0 20 20"
            fill="none"
            stroke="currentColor"
            stroke-width="1.75"
            stroke-linecap="round"
            stroke-linejoin="round"
          >
            <template v-if="STATE_TONE[row.state] === 'done'">
              <circle cx="10" cy="10" r="7.25" />
              <path d="M6.75 10.25l2.25 2.25 4.25-4.75" />
            </template>
            <template v-else-if="STATE_TONE[row.state] === 'stopped'">
              <circle cx="10" cy="10" r="7.25" />
              <path d="M7.75 7.75l4.5 4.5M12.25 7.75l-4.5 4.5" />
            </template>
            <template v-else-if="STATE_TONE[row.state] === 'active'">
              <circle cx="10" cy="10" r="7.25" />
              <circle
                class="animate-pulse motion-reduce:animate-none"
                cx="10"
                cy="10"
                r="2.5"
                fill="currentColor"
                stroke="none"
              />
            </template>
            <circle v-else cx="10" cy="10" r="7.25" />
          </svg>
        </span>

        <!-- The same 16px pixel art as the Cards page, scaled to 24px so it stays crisp. -->
        <img
          v-if="iconOf(row)?.url"
          :src="iconOf(row)!.url!"
          data-test="track-icon"
          class="h-6 w-6 flex-shrink-0 image-pixelated"
          alt=""
          @error="markBroken(row)"
        />
        <span
          v-else
          data-test="track-icon-placeholder"
          class="h-6 w-6 flex-shrink-0 rounded border border-dashed border-gray-400"
          aria-hidden="true"
        />

        <div class="min-w-0 flex-1">
          <p class="truncate text-sm text-gray-900">
            <span class="tabular-nums text-gray-500">{{ row.number }}</span>
            {{ row.title }}
          </p>
          <p class="text-xs" :class="TONE_TEXT[STATE_TONE[row.state]]">{{ labelFor(row) }}</p>
          <p data-test="track-icon-source" class="text-xs text-gray-600">
            {{ iconText(row) }}
          </p>
          <div
            v-if="row.state === 'transcoding' && row.percent !== null"
            role="progressbar"
            aria-valuemin="0"
            aria-valuemax="100"
            :aria-valuenow="row.percent"
            :aria-label="`Yoto is processing track ${row.number}`"
            class="mt-1.5 h-1 w-full rounded-full bg-gray-100"
          >
            <div
              class="h-1 rounded-full bg-yoto-blue transition-[width] duration-300 motion-reduce:transition-none"
              :style="{ width: `${row.percent}%` }"
            />
          </div>
        </div>
      </li>
    </ol>
  </div>
</template>

<style scoped>
.image-pixelated {
  image-rendering: pixelated;
}
</style>
