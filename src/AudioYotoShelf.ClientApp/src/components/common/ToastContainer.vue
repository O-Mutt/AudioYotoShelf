<script setup lang="ts">
import { useToast, type ToastVariant } from '@/composables/useToast'

const { toasts, dismiss, pause, resume } = useToast()

function onFocusOut(id: string, event: FocusEvent) {
  const toast = event.currentTarget as HTMLElement
  // Focus moving between elements inside the same toast keeps it open.
  if (!toast.contains(event.relatedTarget as Node | null)) resume(id, 'focus')
}

function variantClasses(variant: ToastVariant) {
  switch (variant) {
    case 'success':
      return 'bg-yoto-green-dark text-white'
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
          @mouseenter="pause(toast.id, 'hover')"
          @mouseleave="resume(toast.id, 'hover')"
          @focusin="pause(toast.id, 'focus')"
          @focusout="onFocusOut(toast.id, $event)"
          class="rounded-lg pl-4 pr-1 py-3 shadow-lg cursor-pointer flex items-center gap-2 sm:min-w-[280px]"
          :class="variantClasses(toast.variant)"
        >
          <span class="font-bold text-lg leading-none" aria-hidden="true">
            {{ variantIcon(toast.variant) }}
          </span>
          <span class="text-sm flex-1">{{ toast.message }}</span>
          <button
            type="button"
            aria-label="Dismiss"
            class="shrink-0 -my-2 inline-flex items-center justify-center min-h-11 min-w-11 rounded leading-none opacity-80 hover:opacity-100 focus-visible:opacity-100 focus-visible:outline-2 focus-visible:outline-white"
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
