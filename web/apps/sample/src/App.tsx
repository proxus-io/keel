import { KeelProvider, type EntityMeta } from '@keel/react'
import { RouterProvider } from '@tanstack/react-router'
import type { User } from 'oidc-client-ts'
import { useEffect, useState } from 'react'
import { currentToken, signIn, userManager } from './auth'
import { config } from './config'
import { LoginScreen } from './LoginScreen'
import { createAppRegistry } from './registry'
import { createAppRouter } from './router'

/** New objects are owned by their creator: object rules such as OwnerId = currentUserId must hold for inserts. */
const ownerDefaults = (userId: string) => (entity: EntityMeta) =>
  entity.members.some((m) => m.name === 'OwnerId' && m.canCreate && m.dataType === 'guid') ? { OwnerId: userId } : {}

function SignedIn({ user }: { user: User }) {
  const [router] = useState(() => createAppRouter(user))
  const [registry] = useState(createAppRegistry)
  return (
    <KeelProvider
      baseUrl={config.apiBaseUrl}
      getToken={currentToken}
      onUnauthorized={() => void signIn()}
      registry={registry}
      user={{ id: user.profile.sub, name: user.profile.preferred_username }}
      newObjectDefaults={ownerDefaults(user.profile.sub)}
    >
      <RouterProvider router={router} />
    </KeelProvider>
  )
}

export function App({ initialError }: { initialError?: string | null }) {
  const [user, setUser] = useState<User | null | undefined>(undefined)
  useEffect(() => {
    let active = true
    void userManager.getUser().then((u) => active && setUser(u && !u.expired ? u : null))
    const onLoaded = (u: User) => setUser(u)
    const onUnloaded = () => setUser(null)
    userManager.events.addUserLoaded(onLoaded)
    userManager.events.addUserUnloaded(onUnloaded)
    return () => {
      active = false
      userManager.events.removeUserLoaded(onLoaded)
      userManager.events.removeUserUnloaded(onUnloaded)
    }
  }, [])
  if (user === undefined) return null
  if (!user) return <LoginScreen onSignIn={() => void signIn()} error={initialError} />
  // Keyed by subject: a different user gets fresh caches, registry and router.
  return <SignedIn key={user.profile.sub} user={user} />
}
