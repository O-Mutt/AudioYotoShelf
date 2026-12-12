<script setup lang="ts">
defineProps<{ selected: boolean }>()
</script>

<template>
  <!-- Decorative: the book's toggle button carries aria-pressed. -->
  <span
    aria-hidden="true"
    class="w-6 h-6 shrink-0 rounded-full border-2 flex items-center justify-center transition-colors"
    :class="selected ? 'bg-yoto-blue border-yoto-blue' : 'bg-white/80 border-gray-300'"
  >
    <svg
      v-if="selected"
      xmlns="http://www.w3.org/2000/svg"
      class="h-4 w-4 text-white"
      viewBox="0 0 20 20"
      fill="currentColor"
    >
      <path
        fill-rule="evenodd"
        d="M16.707 5.293a1 1 0 010 1.414l-8 8a1 1 0 01-1.414 0l-4-4a1 1 0 011.414-1.414L8 12.586l7.293-7.293a1 1 0 011.414 0z"
        clip-rule="evenodd"
      />
    </svg>
  </span>
</template>
