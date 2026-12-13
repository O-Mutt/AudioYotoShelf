<script setup lang="ts">
import { onCoverError } from '@/utils/coverPlaceholder'
import type { AbsLibraryItem } from '@/types'
import BookLink from './BookLink.vue'
import SelectionTick from './SelectionTick.vue'
import { bookAuthors, bookTitle, formatDuration } from './bookMeta'

defineProps<{
  item: AbsLibraryItem
  coverUrl: string
  selectionMode: boolean
  selected: boolean
}>()

const emit = defineEmits<{
  toggle: [itemId: string]
  'select-start': [itemId: string]
}>()
</script>

<template>
  <BookLink
    :item-id="item.id"
    :selection-mode="selectionMode"
    :selected="selected"
    :data-testid="`book-card-${item.id}`"
    class="card block w-full hover:shadow-md hover:-translate-y-0.5 motion-reduce:transform-none motion-reduce:transition-none transition-all p-0 overflow-hidden relative focus-visible:outline-offset-2"
    :class="{ 'ring-2 ring-yoto-blue': selectionMode && selected }"
    @toggle="emit('toggle', $event)"
    @select-start="emit('select-start', $event)"
  >
    <SelectionTick v-if="selectionMode" :selected="selected" class="absolute top-2 left-2 z-10" />
    <img
      :src="coverUrl"
      alt=""
      class="w-full aspect-[2/3] object-cover bg-gray-100"
      loading="lazy"
      @error="onCoverError"
    />
    <div class="p-3">
      <h2 class="font-medium text-sm text-gray-900 line-clamp-2">{{ bookTitle(item) }}</h2>
      <p class="text-xs text-gray-500 mt-1 line-clamp-1">{{ bookAuthors(item) }}</p>
      <p v-if="item.media" class="text-xs text-gray-500 mt-1">
        {{ formatDuration(item.media.duration) }} · {{ item.media.numChapters }} chapter{{
          item.media.numChapters === 1 ? '' : 's'
        }}
      </p>
    </div>
  </BookLink>
</template>
