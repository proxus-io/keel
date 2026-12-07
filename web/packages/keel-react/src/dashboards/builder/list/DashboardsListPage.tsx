import { Button, Group, Loader, Menu, MultiSelect, NavLink, Paper, SegmentedControl, SimpleGrid, Stack, Text, TextInput, Title } from '@mantine/core'
import { useMediaQuery } from '@mantine/hooks'
import { IconChevronDown, IconFolder, IconFolders, IconPlus, IconSearch } from '@tabler/icons-react'
import { Link } from '@tanstack/react-router'
import { useState } from 'react'
import { useKeel } from '../../../context'
import { t } from '../../../i18n/i18n'
import { ProblemAlert } from '../../../views/common/ProblemAlert'
import { useDashboards } from '../../api/hooks'
import { dashPaths } from '../dashPaths'
import { allTags, filterDashboards, folderTree, sortDashboards, type FolderNode, type ListTab } from '../model/listModel'
import { useDashboardPrefs } from '../model/prefs'
import { TEMPLATE_IDS } from '../model/templates'
import { ShareDashboardDialog } from '../ShareDialog'
import { DashboardCard } from './DashboardCard'
import { TemplateCards } from './TemplateCards'

/** `/_keel/dashboards`: every dashboard the caller can see (runtime and code), with folders, tags, search and the starter templates. */
export function DashboardsListPage() {
  const list = useDashboards()
  const prefs = useDashboardPrefs()
  const { readOnly } = useKeel()
  const wide = useMediaQuery('(min-width: 62em)')
  const [search, setSearch] = useState('')
  const [folder, setFolder] = useState('')
  const [tags, setTags] = useState<string[]>([])
  const [tab, setTab] = useState<ListTab>('all')
  const [sharing, setSharing] = useState<string | null>(null)
  const items = list.data?.items ?? []
  const canCreate = !!list.data?.canCreate && !readOnly
  const shown = sortDashboards(filterDashboards(items, { search, folder, tags, tab }), prefs.starred)
  const tree = folderTree(items)
  const runtimeCount = items.filter((i) => i.kind === 'runtime').length
  return (
    <Stack gap="md" p="md" data-testid="keel-dashbuild-list">
      <Group justify="space-between" align="flex-start">
        <Stack gap={4}>
          <Title order={1} fz="lg" fw={650}>{t('dashbuild.list.title')}</Title>
          <Text c="dimmed" fz="sm" maw={760}>{t('dashbuild.list.intro')}</Text>
        </Stack>
        {canCreate ? (
          <Group gap={0} wrap="nowrap">
            <Button component={Link} to={dashPaths.create()} leftSection={<IconPlus size={16} />} size="sm"
              style={{ borderTopRightRadius: 0, borderBottomRightRadius: 0 }} data-testid="keel-dashbuild-new">
              {t('dashbuild.list.new')}
            </Button>
            <Menu position="bottom-end">
              <Menu.Target>
                <Button size="sm" px={8} style={{ borderTopLeftRadius: 0, borderBottomLeftRadius: 0, borderLeft: '1px solid rgba(255,255,255,0.3)' }}
                  aria-label={t('dashbuild.list.fromTemplate')}><IconChevronDown size={14} /></Button>
              </Menu.Target>
              <Menu.Dropdown>
                <Menu.Label>{t('dashbuild.list.fromTemplate')}</Menu.Label>
                {TEMPLATE_IDS.map((id) => <Menu.Item key={id} component={Link} to={dashPaths.create(id)}>{t(`dashbuild.template.${id}`)}</Menu.Item>)}
              </Menu.Dropdown>
            </Menu>
          </Group>
        ) : null}
      </Group>
      {list.isLoading ? (
        <Group justify="center" mt="xl"><Loader size="sm" aria-label={t('common.loading')} /></Group>
      ) : list.error ? (
        <ProblemAlert error={list.error} onRetry={() => void list.refetch()} />
      ) : (
        <>
          {runtimeCount === 0 && canCreate ? (
            <Paper withBorder radius="md" p="md" data-testid="keel-dashbuild-list-empty">
              <Stack gap="sm">
                <Text fw={600}>{t('dashbuild.list.emptyTitle')}</Text>
                <Text fz="sm" c="dimmed">{t('dashbuild.list.emptyHint')}</Text>
                <TemplateCards />
              </Stack>
            </Paper>
          ) : null}
          <Group gap="sm" align="flex-end" wrap="wrap">
            <TextInput leftSection={<IconSearch size={14} />} placeholder={t('dashbuild.search')} value={search} onChange={(e) => setSearch(e.currentTarget.value)}
              style={{ flex: 1, minWidth: 200 }} aria-label={t('dashbuild.search')} data-testid="keel-dashbuild-search" />
            <SegmentedControl value={tab} onChange={(v) => setTab(v as ListTab)}
              data={(['all', 'personal', 'shared'] as const).map((v) => ({ value: v, label: t(`dashbuild.list.tab.${v}`) }))} data-testid="keel-dashbuild-tabs" />
            {allTags(items).length ? (
              <MultiSelect data={allTags(items)} value={tags} onChange={setTags} placeholder={t('dashbuild.list.tags')} clearable searchable w={220}
                aria-label={t('dashbuild.list.tags')} />
            ) : null}
          </Group>
          <Group align="flex-start" gap="md" wrap="nowrap">
            {wide && tree.length ? (
              <Paper withBorder radius="md" p={4} w={240} style={{ flexShrink: 0 }} data-testid="keel-dashbuild-folders">
                <NavLink label={t('dashbuild.list.allFolders')} leftSection={<IconFolders size={16} />} active={folder === ''} onClick={() => setFolder('')} />
                {tree.map((n) => <FolderLink key={n.path} node={n} active={folder} onSelect={setFolder} />)}
              </Paper>
            ) : null}
            <Stack gap="sm" style={{ flex: 1, minWidth: 0 }}>
              {folder ? <Text fz="sm" c="dimmed"><IconFolder size={14} /> {folder}</Text> : null}
              {shown.length === 0 ? (
                <Text c="dimmed" fz="sm" data-testid="keel-dashbuild-list-none">{t('dashbuild.list.none')}</Text>
              ) : (
                <SimpleGrid cols={{ base: 1, sm: 2, lg: 3, xl: 4 }} spacing="sm">
                  {shown.map((d) => (
                    <DashboardCard key={`${d.kind}:${d.id}`} item={d} starred={prefs.starred.includes(d.id)} canCreate={canCreate} onShare={setSharing} />
                  ))}
                </SimpleGrid>
              )}
            </Stack>
          </Group>
        </>
      )}
      <ShareDashboardDialog id={sharing} canShare={!!list.data?.canShare} onClose={() => setSharing(null)} />
    </Stack>
  )
}

function FolderLink({ node, active, onSelect }: { node: FolderNode; active: string; onSelect: (path: string) => void }) {
  const open = active === node.path || active.startsWith(`${node.path}/`)
  return (
    <NavLink label={node.name} rightSection={<Text fz="xs" c="dimmed">{node.count}</Text>} leftSection={<IconFolder size={16} />}
      active={active === node.path} opened={open} onClick={() => onSelect(node.path)} childrenOffset={12} data-testid="keel-dashbuild-folder-link">
      {node.children.length ? node.children.map((c) => <FolderLink key={c.path} node={c} active={active} onSelect={onSelect} />) : undefined}
    </NavLink>
  )
}
