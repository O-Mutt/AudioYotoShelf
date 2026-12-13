<script lang="ts">
export type StatusBadgeTone = 'success' | 'info' | 'warning' | 'danger' | 'neutral'

// The colour names that utils/seriesCardBadges and utils/transferStatus return, so a screen can
// pass their tone through without its own colour map.
const COLOUR_TONES: Record<'green' | 'blue' | 'amber' | 'red' | 'gray', StatusBadgeTone> = {
  green: 'success',
  blue: 'info',
  amber: 'warning',
  red: 'danger',
  gray: 'neutral',
}

export function toneFromColour(colour: keyof typeof COLOUR_TONES): StatusBadgeTone {
  return COLOUR_TONES[colour]
}
</script>

<script setup lang="ts">
withDefaults(defineProps<{ tone?: StatusBadgeTone; size?: 'sm' | 'md' }>(), {
  tone: 'neutral',
  size: 'sm',
})

// Each pair is above 4.5:1. The -dark shades on the light tints, because yoto-green and
// yoto-orange themselves are about 2:1 as text.
const TONE_CLASSES: Record<StatusBadgeTone, string> = {
  success: 'bg-yoto-green/15 text-yoto-green-dark',
  info: 'bg-yoto-blue/10 text-yoto-blue-dark',
  warning: 'bg-yoto-orange/15 text-yoto-orange-dark',
  danger: 'bg-yoto-red/10 text-yoto-red',
  neutral: 'bg-gray-100 text-gray-700',
}
</script>

<template>
  <span
    class="inline-flex items-center rounded-full font-medium"
    :class="[TONE_CLASSES[tone], size === 'md' ? 'px-3 py-1 text-sm' : 'px-2 py-0.5 text-xs']"
    :data-tone="tone"
  >
    <slot />
  </span>
</template>
