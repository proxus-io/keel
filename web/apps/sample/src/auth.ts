import { UserManager, WebStorageStateStore, type User } from 'oidc-client-ts'
import { config } from './config'

export const CALLBACK_PATH = '/auth/callback'
export const SILENT_PATH = '/auth/silent-renew'

/**
 * Keycloak (public client keel-web) with Authorization Code + PKCE (S256). Tokens live in sessionStorage (per tab).
 * Silent renew uses the refresh token when Keycloak issued one, otherwise a hidden iframe on SILENT_PATH.
 */
export const userManager = new UserManager({
  authority: config.oidcAuthority,
  client_id: config.oidcClientId,
  redirect_uri: `${window.location.origin}${CALLBACK_PATH}`,
  silent_redirect_uri: `${window.location.origin}${SILENT_PATH}`,
  post_logout_redirect_uri: `${window.location.origin}/`,
  response_type: 'code',
  scope: 'openid profile',
  automaticSilentRenew: true,
  loadUserInfo: false,
  userStore: new WebStorageStateStore({ store: window.sessionStorage }),
})

export interface ReturnState {
  returnTo: string
}

export const signIn = (returnTo: string = window.location.pathname + window.location.search) =>
  userManager.signinRedirect({ state: { returnTo } satisfies ReturnState })

export const signOut = () => userManager.signoutRedirect()

/** Completes a redirect sign-in and returns the path to continue at. */
export const completeSignIn = async (): Promise<string> => {
  const user = await userManager.signinRedirectCallback()
  const state = user.state as ReturnState | undefined
  const target = state?.returnTo ?? '/'
  return target.startsWith('/') && !target.startsWith('//') && !target.startsWith(CALLBACK_PATH) ? target : '/'
}

export const currentToken = async (): Promise<string | null> => {
  const user = await userManager.getUser()
  return user && !user.expired ? user.access_token : null
}

/** Realm roles from the access token (for display only; the server enforces permissions from the same token). */
export const realmRoles = (user: User): string[] => {
  try {
    const payload = JSON.parse(atob(user.access_token.split('.')[1]!.replace(/-/g, '+').replace(/_/g, '/'))) as {
      realm_access?: { roles?: string[] }
    }
    return (payload.realm_access?.roles ?? []).filter((r) => !r.startsWith('default-roles') && r !== 'offline_access' && r !== 'uma_authorization')
  } catch {
    return []
  }
}
