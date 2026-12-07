import { Alert, Group, SegmentedControl, Select, Stack, Table, Text, TextInput, ThemeIcon, Tooltip } from '@mantine/core'
import { IconAlertTriangle, IconCheck, IconKey, IconMinus } from '@tabler/icons-react'
import type { ImportDateFormat, ImportInspection, ImportMatchMode, ImportMember, ImportNumberFormat } from '../../api/importTypes'
import { t } from '../../i18n/i18n'
import { applyChoice, applyMatch, mappedMembers, matchColumn, requiredMissing, type MappingState } from './importModel'

export interface MappingStepProps {
  inspection: ImportInspection
  mapping: MappingState
  onChange: (next: MappingState) => void
}

const IGNORE = '__ignore'

const matchLabel = (mode: ImportMatchMode, member: ImportMember): string =>
  mode === 'id'
    ? t('import.match.id')
    : t(mode === 'key' ? 'import.match.key' : 'import.match.display', { member: member.matchCaptions?.[mode] ?? member.caption })

/** Step 2: one row per file column (header, samples, target member, reference match mode, status), the match-key note and options. */
export function MappingStep({ inspection, mapping, onChange }: MappingStepProps) {
  const used = mappedMembers(mapping)
  const missing = requiredMissing(mapping, inspection)
  const key = matchColumn(mapping, inspection)
  const options = (current: string | null) => {
    const item = (m: ImportMember) => ({ value: m.name, label: m.caption, disabled: used.has(m.name) && m.name !== current })
    return [
      { group: t('import.required'), items: inspection.members.filter((m) => m.required).map(item) },
      { group: t('import.optional'), items: [{ value: IGNORE, label: t('import.ignore') }, ...inspection.members.filter((m) => !m.required).map(item)] },
    ]
  }

  return (
    <Stack gap="sm">
      <Alert color={key ? 'blue' : 'gray'} icon={<IconKey size={16} />} data-testid="keel-import-key-note">
        {key ? t('import.keyColumn', { member: key.caption }) : t('import.noKey')}
      </Alert>
      {missing.map((m) => (
        <Alert key={m.name} color="yellow" icon={<IconAlertTriangle size={16} />} py={6}>
          {t('import.requiredMissing', { member: m.caption })}
        </Alert>
      ))}
      {inspection.detected.ambiguousNumbers ? (
        <Alert color="yellow" py={6}>
          {t('import.ambiguousNumbers')}
        </Alert>
      ) : null}
      <Table striped withTableBorder verticalSpacing={4} data-testid="keel-import-mapping">
        <Table.Thead>
          <Table.Tr>
            <Table.Th>{t('import.column')}</Table.Th>
            <Table.Th>{t('import.sample')}</Table.Th>
            <Table.Th w={240}>{t('import.target')}</Table.Th>
            <Table.Th w={200}>{t('import.matchBy')}</Table.Th>
            <Table.Th w={36} />
          </Table.Tr>
        </Table.Thead>
        <Table.Tbody>
          {inspection.columns.map((c) => {
            const choice = mapping.columns[c.index] ?? { member: null }
            const member = inspection.members.find((m) => m.name === choice.member)
            const modes = member?.reference ? (member.matchModes ?? []) : []
            const auto = !!choice.member && choice.member === c.suggested
            return (
              <Table.Tr key={c.index} data-testid={`keel-import-map-row-${c.index}`} data-header={c.header} data-member={choice.member ?? ''}>
                <Table.Td fw={500}>{c.header || `#${c.index + 1}`}</Table.Td>
                <Table.Td>
                  <Text fz="xs" c="dimmed" lineClamp={2}>
                    {c.samples.join(' · ')}
                  </Text>
                </Table.Td>
                <Table.Td>
                  <Select size="xs" aria-label={t('import.target')} data={options(choice.member)} value={choice.member ?? IGNORE}
                    allowDeselect={false} disabled={c.errorsColumn} searchable
                    onChange={(v) => onChange(applyChoice(mapping, inspection, c.index, !v || v === IGNORE ? null : v))} />
                </Table.Td>
                <Table.Td>
                  {member && modes.length > 0 ? (
                    <Select size="xs" aria-label={t('import.matchBy')} allowDeselect={false} data-testid={`keel-import-match-${c.index}`}
                      data={modes.map((mode) => ({ value: mode, label: matchLabel(mode, member) }))} value={choice.match ?? modes[0]}
                      onChange={(v) => v && onChange(applyMatch(mapping, c.index, v as ImportMatchMode))} />
                  ) : null}
                </Table.Td>
                <Table.Td>
                  <Tooltip label={choice.member ? (member?.required ? t('import.required') : t('import.optional')) : t('import.ignore')}>
                    <ThemeIcon size="sm" variant="light" color={choice.member ? (auto ? 'teal' : 'blue') : 'gray'}>
                      {choice.member ? <IconCheck size={12} /> : <IconMinus size={12} />}
                    </ThemeIcon>
                  </Tooltip>
                </Table.Td>
              </Table.Tr>
            )
          })}
        </Table.Tbody>
      </Table>
      <Group gap="lg" align="flex-end" wrap="wrap">
        <Stack gap={2}>
          <Text fz="xs" fw={500}>
            {t('import.numberFormat')}
          </Text>
          <SegmentedControl size="xs" data-testid="keel-import-number-format" value={mapping.numberFormat}
            data={[{ value: 'comma', label: '1.234,56' }, { value: 'dot', label: '1,234.56' }]}
            onChange={(v) => onChange({ ...mapping, numberFormat: v as ImportNumberFormat })} />
        </Stack>
        <Stack gap={2}>
          <Text fz="xs" fw={500}>
            {t('import.dateFormat')}
          </Text>
          <SegmentedControl size="xs" data-testid="keel-import-date-format" value={mapping.dateFormat}
            data={[{ value: 'dmy', label: '31.12.2026' }, { value: 'mdy', label: '12/31/2026' }, { value: 'ymd', label: '2026-12-31' }]}
            onChange={(v) => onChange({ ...mapping, dateFormat: v as ImportDateFormat })} />
        </Stack>
        <Stack gap={2}>
          <Text fz="xs" fw={500}>
            {t('import.emptyCells')}
          </Text>
          <SegmentedControl size="xs" value={mapping.emptyCells}
            data={[{ value: 'keep', label: t('import.keep') }, { value: 'clear', label: t('import.clear') }]}
            onChange={(v) => onChange({ ...mapping, emptyCells: v as 'keep' | 'clear' })} />
        </Stack>
        <TextInput size="xs" w={180} label={t('import.timeZone')} value={mapping.timeZone ?? ''}
          onChange={(e) => onChange({ ...mapping, timeZone: e.currentTarget.value || undefined })} />
      </Group>
    </Stack>
  )
}
