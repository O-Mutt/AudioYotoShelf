<script setup lang="ts">
import { computed } from 'vue'
import { onCoverError } from '@/utils/coverPlaceholder'
import type { AbsLibraryItem } from '@/types'
import BookLink from './BookLink.vue'
import SelectionTick from './SelectionTick.vue'
import { bookAuthors, bookSeries, bookTitle, formatDuration } from './bookMeta'

const props = defineProps<{
  item: AbsLibraryItem
  coverUrl: string
  selectionMode: boolean
  selected: boolean
}>()

const emit = defineEmits<{
  toggle: [itemId: string]
  'select-start': [itemId: string]
}>()

const title = computed(() => bookTitle(props.item))
const series = computed(() => bookSeries(props.item))
</script>

<template>
  <!--
    Below sm the series, duration and chapters wrap under the title; from sm the meta wrapper
    becomes `contents`, so its three children drop into their own grid columns. The desktop row
    is 51px tall so the list shows at least twice as many books as the card grid at 1440x900.
  -->
  <BookLink
    :item-id="item.id"
    :selection-mode="selectionMode"
    :selected="selected"
    :data-testid="`book-row-${item.id}`"
    class="grid w-full min-h-11 grid-cols-[auto_minmax(0,1fr)] items-center gap-x-3 px-3 py-1.5 transition-colors focus-visible:-outline-offset-2 sm:grid-cols-[auto_minmax(0,2fr)_minmax(0,1fr)_4.5rem_6rem] sm:gap-x-4 sm:px-4 sm:py-1"
    :class="selectionMode && selected ? 'bg-yoto-blue/10' : 'hover:bg-gray-50'"
    @toggle="emit('toggle', $event)"
    @select-start="emit('select-start', $event)"
  >
    <span class="row-span-2 flex items-center gap-3 sm:row-span-1">
      <SelectionTick v-if="selectionMode" :selected="selected" />
      <img
        :src="coverUrl"
        alt=""
        width="32"
        height="48"
        class="h-12 w-8 rounded object-cover bg-gray-100 sm:h-10.5 sm:w-7"
        loading="lazy"
        @error="onCoverError"
      />
    </span>

    <span class="min-w-0">
      <span class="block truncate text-sm font-medium text-gray-900" :title="title">
        {{ title }}
      </span>
      <span class="block truncate text-xs text-gray-600">{{ bookAuthors(item) }}</span>
    </span>

    <span
      class="col-start-2 mt-0.5 flex min-w-0 flex-wrap items-center gap-x-3 gap-y-0.5 text-xs text-gray-500 sm:contents sm:text-sm"
    >
      <span
        class="flex min-w-0 items-center gap-1.5"
        :class="{ 'max-sm:hidden': !series }"
        data-test="row-series"
      >
        <template v-if="series">
          <span class="truncate" :title="series.name">{{ series.name }}</span>
          <span
            v-if="series.sequence"
            class="shrink-0 rounded-full bg-yoto-blue/10 px-1.5 py-0.5 text-xs font-bold text-yoto-blue-dark"
          >
            #{{ series.sequence }}
          </span>
        </template>
      </span>
      <span class="tabular-nums sm:text-right" data-test="row-duration">
        <template v-if="item.media">{{ formatDuration(item.media.duration) }}</template>
      </span>
      <span class="tabular-nums sm:text-right" data-test="row-chapters">
        <template v-if="item.media">
          {{ item.media.numChapters }} chapter{{ item.media.numChapters === 1 ? '' : 's' }}
        </template>
      </span>
    </span>
  </BookLink>
</template>
