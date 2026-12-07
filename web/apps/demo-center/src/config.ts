/** Build-time configuration (see .env). */
export const config = {
  apiBaseUrl: import.meta.env.VITE_KEEL_API ?? 'http://localhost:5090/api',
} as const

/** API origin without the /api suffix (health checks). */
export const apiOrigin = config.apiBaseUrl.replace(/\/api\/?$/, '')
