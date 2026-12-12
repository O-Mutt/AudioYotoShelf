/// <reference types="vite/client" />

interface ImportMetaEnv {
  /** Set by vite.config.ts at build time. */
  readonly VITE_APP_VERSION?: string
}

declare module '*.vue' {
  import type { DefineComponent } from 'vue'
  const component: DefineComponent<{}, {}, any>
  export default component
}
