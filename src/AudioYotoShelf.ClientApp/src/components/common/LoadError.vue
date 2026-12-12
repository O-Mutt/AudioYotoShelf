<script setup lang="ts">
defineProps<{ message: string }>()
defineEmits<{ retry: [] }>()
</script>

<template>
  <div role="alert" data-test="load-error" class="text-center py-12 px-4">
    <p class="text-sm text-red-700">{{ message }}</p>
    <button
      type="button"
      data-test="retry"
      class="mt-4 min-h-11 btn-secondary text-sm"
      @click="$emit('retry')"
    >
      Try again
    </button>
  </div>
</template>
