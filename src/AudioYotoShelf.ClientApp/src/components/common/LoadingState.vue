<script setup lang="ts">
defineProps<{ label: string }>()
</script>

<template>
  <div role="status" class="text-center py-12">
    <div
      aria-hidden="true"
      class="inline-block h-8 w-8 animate-spin motion-reduce:animate-none rounded-full border-4 border-yoto-blue border-r-transparent"
    />
    <p class="mt-3 text-sm text-gray-500">{{ label }}</p>
  </div>
</template>
