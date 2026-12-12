<script setup lang="ts">
import { nextTick, onBeforeUnmount, ref, useId, watch } from 'vue'
import { useConfirm } from '@/composables/useConfirm'

const { isOpen, options, handleConfirm, handleCancel } = useConfirm()

const titleId = useId()
const messageId = useId()
const dialogRef = ref<HTMLElement | null>(null)
const cancelRef = ref<HTMLButtonElement | null>(null)
const confirmRef = ref<HTMLButtonElement | null>(null)
let returnFocusTo: HTMLElement | null = null

function onKeydown(event: KeyboardEvent) {
  if (event.key === 'Escape') {
    event.preventDefault()
    handleCancel()
    return
  }
  if (event.key === 'Tab') trapFocus(event)
}

// The dialog is modal, so Tab cycles between its buttons instead of reaching the page behind it.
function trapFocus(event: KeyboardEvent) {
  const buttons = [cancelRef.value, confirmRef.value].filter((b): b is HTMLButtonElement => !!b)
  if (buttons.length === 0) return
  const first = buttons[0]!
  const last = buttons[buttons.length - 1]!
  const active = document.activeElement
  const inside = dialogRef.value?.contains(active) ?? false
  if (event.shiftKey && (active === first || !inside)) {
    event.preventDefault()
    last.focus()
  } else if (!event.shiftKey && (active === last || !inside)) {
    event.preventDefault()
    first.focus()
  }
}

watch(isOpen, async (open) => {
  if (open) {
    returnFocusTo = document.activeElement instanceof HTMLElement ? document.activeElement : null
    document.addEventListener('keydown', onKeydown)
    await nextTick()
    // Start on Cancel for a destructive action, so a stray Enter does not confirm it.
    const target = options.value.variant === 'danger' ? cancelRef.value : confirmRef.value
    target?.focus()
  } else {
    document.removeEventListener('keydown', onKeydown)
    if (returnFocusTo?.isConnected) returnFocusTo.focus()
    returnFocusTo = null
  }
})

onBeforeUnmount(() => document.removeEventListener('keydown', onKeydown))
</script>

<template>
  <Teleport to="body">
    <Transition
      enter-active-class="transition-opacity duration-200"
      leave-active-class="transition-opacity duration-150"
      enter-from-class="opacity-0"
      leave-to-class="opacity-0"
    >
      <div v-if="isOpen" class="fixed inset-0 z-50 flex items-center justify-center">
        <!-- Backdrop -->
        <div class="absolute inset-0 bg-black/50" aria-hidden="true" @click="handleCancel" />

        <div
          ref="dialogRef"
          role="dialog"
          aria-modal="true"
          :aria-labelledby="titleId"
          :aria-describedby="messageId"
          class="relative bg-white rounded-xl shadow-xl max-w-md w-full mx-4 p-6"
        >
          <h3 :id="titleId" class="text-lg font-semibold text-gray-900">{{ options.title }}</h3>
          <p :id="messageId" class="mt-2 text-sm text-gray-600">{{ options.message }}</p>

          <div class="mt-6 flex justify-end gap-3">
            <button
              ref="cancelRef"
              type="button"
              @click="handleCancel"
              class="btn-secondary text-sm"
            >
              {{ options.cancelText }}
            </button>
            <button
              ref="confirmRef"
              type="button"
              @click="handleConfirm"
              class="text-sm"
              :class="options.variant === 'danger' ? 'btn-danger' : 'btn-primary'"
            >
              {{ options.confirmText }}
            </button>
          </div>
        </div>
      </div>
    </Transition>
  </Teleport>
</template>
