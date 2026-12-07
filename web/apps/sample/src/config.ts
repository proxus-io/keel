/** Build-time configuration (see .env). */
export const config = {
  apiBaseUrl: import.meta.env.VITE_KEEL_API ?? 'http://localhost:5080/api',
  oidcAuthority: import.meta.env.VITE_OIDC_AUTHORITY ?? 'http://localhost:58080/realms/keel',
  oidcClientId: import.meta.env.VITE_OIDC_CLIENT_ID ?? 'keel-web',
} as const
