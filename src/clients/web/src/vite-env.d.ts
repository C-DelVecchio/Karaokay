/// <reference types="vite/client" />

interface ImportMetaEnv {
  /**
   * Absolute API origin used when the SPA and the API are on different hosts (Azure Static Web
   * Apps + Container App). Empty/undefined keeps every request same-origin.
   */
  readonly VITE_API_BASE_URL?: string;
}

interface ImportMeta {
  readonly env: ImportMetaEnv;
}
