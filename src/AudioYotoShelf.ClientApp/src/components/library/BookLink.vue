<script setup lang="ts">
import { computed } from 'vue'
import { RouterLink } from 'vue-router'

/**
 * The one interactive element behind a book card and a book list row: a link to Book detail,
 * or, in selection mode, a toggle button with aria-pressed. Layouts style it through `class`.
 */
const props = defineProps<{
  itemId: string
  selectionMode: boolean
  selected: boolean
}>()

const emit = defineEmits<{
  toggle: [itemId: string]
  'select-start': [itemId: string]
}>()

const linkProps = computed(() =>
  props.selectionMode
    ? { type: 'button', 'aria-pressed': props.selected }
    : { to: { name: 'book-detail', params: { itemId: props.itemId } } },
)

function onClick() {
  if (props.selectionMode) emit('toggle', props.itemId)
}
</script>

<template>
  <!-- Right-click is a mouse shortcut into selection mode; the "Select" button is the main way in. -->
  <component
    :is="selectionMode ? 'button' : RouterLink"
    v-bind="linkProps"
    class="cursor-pointer text-left focus-visible:outline-2 focus-visible:outline-yoto-blue"
    @click="onClick"
    @contextmenu.prevent="emit('select-start', itemId)"
  >
    <slot />
  </component>
</template>
