<script setup lang="ts">
import { useLibraryStore, type BookLayout } from '@/stores/libraryStore'

const libraryStore = useLibraryStore()

const options: { value: BookLayout; label: string; icon: string }[] = [
  {
    value: 'cards',
    label: 'Card view',
    icon: 'M3.75 6A2.25 2.25 0 016 3.75h2.25A2.25 2.25 0 0110.5 6v2.25a2.25 2.25 0 01-2.25 2.25H6a2.25 2.25 0 01-2.25-2.25V6zM3.75 15.75A2.25 2.25 0 016 13.5h2.25a2.25 2.25 0 012.25 2.25V18a2.25 2.25 0 01-2.25 2.25H6A2.25 2.25 0 013.75 18v-2.25zM13.5 6a2.25 2.25 0 012.25-2.25H18A2.25 2.25 0 0120.25 6v2.25A2.25 2.25 0 0118 10.5h-2.25a2.25 2.25 0 01-2.25-2.25V6zM13.5 15.75a2.25 2.25 0 012.25-2.25H18a2.25 2.25 0 012.25 2.25V18A2.25 2.25 0 0118 20.25h-2.25A2.25 2.25 0 0113.5 18v-2.25z',
  },
  {
    value: 'list',
    label: 'List view',
    icon: 'M8.25 6.75h12M8.25 12h12m-12 5.25h12M3.75 6.75h.007v.008H3.75V6.75zm.375 0a.375.375 0 11-.75 0 .375.375 0 01.75 0zM3.75 12h.007v.008H3.75V12zm.375 0a.375.375 0 11-.75 0 .375.375 0 01.75 0zm-.375 5.25h.007v.008H3.75v-.008zm.375 0a.375.375 0 11-.75 0 .375.375 0 01.75 0z',
  },
]
</script>

<template>
  <div class="flex rounded-lg bg-gray-100" role="group" aria-label="Book layout">
    <button
      v-for="opt in options"
      :key="opt.value"
      type="button"
      :aria-label="opt.label"
      :title="opt.label"
      :aria-pressed="libraryStore.bookLayout === opt.value"
      :data-testid="`book-layout-${opt.value}`"
      class="flex h-11 w-11 items-center justify-center rounded-lg transition-colors focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-yoto-blue"
      :class="
        libraryStore.bookLayout === opt.value
          ? 'bg-white shadow-sm ring-1 ring-inset ring-gray-200 text-yoto-blue'
          : 'text-gray-500 hover:text-gray-700'
      "
      @click="libraryStore.bookLayout = opt.value"
    >
      <svg
        aria-hidden="true"
        xmlns="http://www.w3.org/2000/svg"
        class="h-5 w-5"
        fill="none"
        viewBox="0 0 24 24"
        stroke-width="1.5"
        stroke="currentColor"
      >
        <path stroke-linecap="round" stroke-linejoin="round" :d="opt.icon" />
      </svg>
    </button>
  </div>
</template>
