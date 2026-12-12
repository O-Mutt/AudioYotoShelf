import { ref } from 'vue'

export type ToastVariant = 'success' | 'error' | 'info'

/** Why a toast's timer is held: the pointer is over it, or focus is inside it. */
export type ToastHold = 'hover' | 'focus'

export interface Toast {
  id: string
  message: string
  variant: ToastVariant
  duration: number
}

interface ToastTimer {
  handle: ReturnType<typeof setTimeout> | null
  remaining: number
  startedAt: number
  holds: Set<ToastHold>
}

// Singleton reactive state shared across all callers
const toasts = ref<Toast[]>([])
const timers = new Map<string, ToastTimer>()
let counter = 0

function startTimer(id: string, timer: ToastTimer) {
  timer.startedAt = Date.now()
  timer.handle = setTimeout(() => dismiss(id), timer.remaining)
}

function addToast(message: string, variant: ToastVariant, duration: number) {
  const id = `toast-${++counter}`
  const toast: Toast = { id, message, variant, duration }

  toasts.value = [...toasts.value, toast]

  // Cap at 5 visible
  if (toasts.value.length > 5) {
    const dropped = toasts.value.slice(0, -5)
    toasts.value = toasts.value.slice(-5)
    dropped.forEach((t) => clearTimer(t.id))
  }

  const timer: ToastTimer = { handle: null, remaining: duration, startedAt: 0, holds: new Set() }
  timers.set(id, timer)
  startTimer(id, timer)
}

function clearTimer(id: string) {
  const timer = timers.get(id)
  if (timer?.handle) clearTimeout(timer.handle)
  timers.delete(id)
}

function dismiss(id: string) {
  clearTimer(id)
  toasts.value = toasts.value.filter((t) => t.id !== id)
}

/**
 * Stops a toast's auto-dismiss while the person reads or reaches it (WCAG 2.2.1). Hover and
 * focus are held separately, so the pointer leaving does not restart a toast that still has focus.
 */
function pause(id: string, hold: ToastHold) {
  const timer = timers.get(id)
  if (!timer) return
  timer.holds.add(hold)
  if (!timer.handle) return
  clearTimeout(timer.handle)
  timer.handle = null
  timer.remaining = Math.max(0, timer.remaining - (Date.now() - timer.startedAt))
}

/** Releases one hold; when none is left, the toast closes after the time it had left. */
function resume(id: string, hold: ToastHold) {
  const timer = timers.get(id)
  if (!timer) return
  timer.holds.delete(hold)
  if (timer.holds.size > 0 || timer.handle) return
  startTimer(id, timer)
}

/**
 * Phase 4: Toast notification composable.
 * SRP: Manages only the notification queue and auto-dismiss.
 * DI: Views call useToast().success() — never manage rendering.
 */
export function useToast() {
  return {
    toasts,
    success(message: string, duration = 5000) {
      addToast(message, 'success', duration)
    },
    error(message: string, duration = 8000) {
      addToast(message, 'error', duration)
    },
    info(message: string, duration = 5000) {
      addToast(message, 'info', duration)
    },
    dismiss,
    pause,
    resume,
  }
}
