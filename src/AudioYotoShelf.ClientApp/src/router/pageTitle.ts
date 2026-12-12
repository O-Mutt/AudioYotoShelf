import { watchEffect } from 'vue'

export const APP_NAME = 'AudioYotoShelf'

export function setPageTitle(title?: string) {
  document.title = title ? `${title} · ${APP_NAME}` : APP_NAME
}

/**
 * Replaces the route's title with one the page knows only after it loads, such as a book's name.
 * Until the getter returns a value, the route's own title from `meta.title` stays.
 */
export function usePageTitle(getTitle: () => string | null | undefined) {
  watchEffect(() => {
    const title = getTitle()
    if (title) setPageTitle(title)
  })
}
