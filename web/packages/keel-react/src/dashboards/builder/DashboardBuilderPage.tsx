import { Alert, Anchor, Group, Loader } from '@mantine/core'
import { Link } from '@tanstack/react-router'
import { useMeta } from '../../api/hooks'
import { t } from '../../i18n/i18n'
import { ProblemAlert } from '../../views/common/ProblemAlert'
import { useDashboard, useDashboards } from '../api/hooks'
import { listWidgets } from '../registry'
import { BuilderEditor } from './BuilderEditor'
import { dashPaths } from './dashPaths'
import { widgetCatalog } from './model/catalog'
import { emptyDoc } from './model/docOps'
import { buildTemplate, isTemplateId } from './model/templates'

const loading = (
  <Group justify="center" mt="xl">
    <Loader size="sm" aria-label={t('common.loading')} />
  </Group>
)

/** `/_keel/d/$id/edit`: the builder of a stored runtime dashboard (the caller must be allowed to edit it). */
export function DashboardBuilderPage({ id }: { id: string }) {
  const record = useDashboard(id)
  const list = useDashboards()
  if (record.isLoading || list.isLoading) return loading
  if (record.error) return <ProblemAlert error={record.error} />
  const r = record.data
  if (!r) return null
  if (!r.canEdit || r.kind !== 'runtime') {
    return (
      <Alert color="gray" variant="light" m="md" title={t('dashbuild.cannotEdit')} data-testid="keel-dashbuild-cannot-edit">
        <Anchor component={Link} to={dashPaths.view(id)} fz="sm">{t('dashbuild.openViewer')}</Anchor>
      </Alert>
    )
  }
  return <BuilderEditor key={r.id} init={{ record: r, doc: r.doc, sharing: r.sharing, canShare: !!list.data?.canShare }} />
}

/** `/_keel/d/new` (`?template=plant|machine|kpis`): a new dashboard, empty or from a starter template built from the caller's meta. */
export function NewDashboardPage({ template }: { template?: string }) {
  const meta = useMeta()
  const list = useDashboards()
  if (meta.isPending || list.isLoading) return loading
  if (list.data && !list.data.canCreate) {
    return <Alert color="gray" variant="light" m="md" data-testid="keel-dashbuild-cannot-create">{t('dashbuild.cannotCreate')}</Alert>
  }
  const catalog = widgetCatalog(listWidgets())
  const fromTemplate = isTemplateId(template) ? buildTemplate(template, meta.data, t(`dashbuild.template.${template}`), catalog) : null
  const doc = fromTemplate ?? emptyDoc(t('dashbuild.newTitle'))
  return <BuilderEditor key={`new:${template ?? ''}`} init={{ record: null, doc, sharing: { scope: 'personal' }, canShare: !!list.data?.canShare }} />
}
