<script setup lang="ts">
import { ref, onErrorCaptured, watch } from 'vue'
import { useRoute } from 'vue-router'

const route = useRoute()
const hasError = ref(false)
const errorMessage = ref('')

onErrorCaptured((err) => {
  hasError.value = true
  errorMessage.value = err instanceof Error ? err.message : String(err)
  console.error('[ErrorBoundary]', err)
  return false // Prevent error from propagating
})

function retry() {
  hasError.value = false
  errorMessage.value = ''
}

// The error belongs to the page that threw it; the next page gets a fresh start.
watch(() => route.fullPath, retry)
</script>

<template>
  <div v-if="hasError" role="alert" class="text-center py-16 px-4">
    <svg
      aria-hidden="true"
      xmlns="http://www.w3.org/2000/svg"
      class="mx-auto h-16 w-16 text-yoto-red/40"
      fill="none"
      viewBox="0 0 24 24"
      stroke-width="1"
      stroke="currentColor"
    >
      <path
        stroke-linecap="round"
        stroke-linejoin="round"
        d="M12 9v3.75m-9.303 3.376c-.866 1.5.217 3.374 1.948 3.374h14.71c1.73 0 2.813-1.874 1.948-3.374L13.949 3.378c-.866-1.5-3.032-1.5-3.898 0L2.697 16.126zM12 15.75h.007v.008H12v-.008z"
      />
    </svg>
    <h1 class="mt-4 text-lg font-medium text-gray-700">Something went wrong</h1>
    <p class="mt-2 text-sm text-gray-500 max-w-md mx-auto">
      An unexpected error occurred. Try refreshing the page or going back.
    </p>
    <details v-if="errorMessage" class="mt-3 max-w-md mx-auto text-left">
      <summary
        class="cursor-pointer py-3 text-center text-sm text-gray-600 hover:text-gray-900 rounded focus-visible:outline-2 focus-visible:outline-yoto-blue"
      >
        Technical details
      </summary>
      <p class="mt-2 text-xs text-gray-600 font-mono bg-gray-100 rounded p-2 break-words">
        {{ errorMessage }}
      </p>
    </details>
    <div class="mt-6 flex justify-center gap-3">
      <button type="button" class="btn-primary text-sm" @click="retry">Try again</button>
      <router-link to="/library" class="btn-secondary text-sm">Go to Library</router-link>
    </div>
  </div>
  <slot v-else />
</template>
