<script setup lang="ts">
import { useToast, type ToastVariant } from '@/composables/useToast'

const { toasts, dismiss } = useToast()

function variantClasses(variant: ToastVariant) {
  switch (variant) {
    case 'success':
      return 'bg-green-600 text-white'
    case 'error':
      return 'bg-yoto-red text-white'
    case 'info':
      return 'bg-yoto-blue text-white'
    default:
      return 'bg-gray-700 text-white'
  }
}

function variantIcon(variant: ToastVariant) {
  switch (variant) {
    case 'success':
      return '✓'
    case 'error':
      return '✕'
    case 'info':
      return 'ℹ'
    default:
      return ''
  }
}
</script>

<template>
  <Teleport to="body">
    <!-- The live region stays mounted so screen readers announce toasts added to it later. -->
    <div
      aria-live="polite"
      aria-label="Notifications"
      class="fixed bottom-4 right-4 left-4 sm:left-auto z-50 flex flex-col gap-2 sm:max-w-sm"
    >
      <TransitionGroup
        enter-active-class="transition-all duration-300 ease-out motion-reduce:transition-none"
        leave-active-class="transition-all duration-200 ease-in motion-reduce:transition-none"
        enter-from-class="translate-x-full opacity-0"
        leave-to-class="translate-x-full opacity-0"
      >
        <div
          v-for="toast in toasts"
          :key="toast.id"
          :role="toast.variant === 'error' ? 'alert' : undefined"
          @click="dismiss(toast.id)"
          class="rounded-lg pl-4 pr-2 py-3 shadow-lg cursor-pointer flex items-center gap-2 sm:min-w-[280px]"
          :class="variantClasses(toast.variant)"
        >
          <span class="font-bold text-lg leading-none" aria-hidden="true">
            {{ variantIcon(toast.variant) }}
          </span>
          <span class="text-sm flex-1">{{ toast.message }}</span>
          <button
            type="button"
            aria-label="Dismiss"
            class="shrink-0 rounded p-1 leading-none opacity-80 hover:opacity-100 focus-visible:opacity-100 focus-visible:outline-2 focus-visible:outline-white"
            @click.stop="dismiss(toast.id)"
          >
            <svg
              aria-hidden="true"
              class="h-4 w-4"
              fill="none"
              stroke="currentColor"
              viewBox="0 0 24 24"
            >
              <path
                stroke-linecap="round"
                stroke-linejoin="round"
                stroke-width="2"
                d="M6 18L18 6M6 6l12 12"
              />
            </svg>
          </button>
        </div>
      </TransitionGroup>
    </div>
  </Teleport>
</template>
