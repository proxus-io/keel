import { Badge, Chip, Group, Text, Tooltip } from '@mantine/core'
import { useQuery } from '@tanstack/react-query'
import { fetchPersonas, type PersonaInfo } from '../auth/personas'
import { useCenterI18n } from './i18n'

export const usePersonas = () => useQuery({ queryKey: ['personas'], queryFn: fetchPersonas, staleTime: Infinity })

export const personaLabel = (id: string, personas: PersonaInfo[] | undefined) => {
  const p = personas?.find((x) => x.id === id)
  return p ? `${p.name} (${p.roles.join(' + ')} · ${p.tenant})` : id
}

/** "Which role should I log in as": the feature's personas as chips, with roles, tenant and description. */
export function PersonaBar({ personas, value, onChange }: { personas: string[]; value: string; onChange: (p: string) => void }) {
  const { t } = useCenterI18n()
  const info = usePersonas()
  const current = info.data?.find((p) => p.id === value)
  return (
    <Group gap="xs" align="center" data-testid="persona-bar">
      <Text fz="sm" fw={600}>
        {t('loginAs')}
      </Text>
      <Chip.Group multiple={false} value={value} onChange={(v) => onChange(v as string)}>
        {personas.map((id) => {
          const p = info.data?.find((x) => x.id === id)
          return (
            <Tooltip key={id} label={p ? p.description : id} withArrow>
              <Chip value={id} size="xs" data-testid={`persona-${id}`}>
                {id}
              </Chip>
            </Tooltip>
          )
        })}
      </Chip.Group>
      {current ? (
        <Group gap={4}>
          <Text fz="xs" c="dimmed">
            {current.name}
          </Text>
          {current.roles.map((r) => (
            <Badge key={r} size="xs" variant="outline">
              {r}
            </Badge>
          ))}
          <Badge size="xs" variant="light" color="gray">
            {current.tenant}
          </Badge>
          {current.locale ? (
            <Badge size="xs" variant="light" color="grape">
              locale {current.locale}
            </Badge>
          ) : null}
        </Group>
      ) : null}
    </Group>
  )
}
