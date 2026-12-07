import { ScheduleButton } from '../../schedules/ScheduleButton'
import { watchDraft } from '../../schedules/scheduleModel'
import { zodResolver } from '@hookform/resolvers/zod'
import { Alert, Badge, Button, Group, Loader, Modal, Paper, Stack, Text, Title } from '@mantine/core'
import { notifications } from '@mantine/notifications'
import { useNavigate } from '@tanstack/react-router'
import { useEffect, useMemo, useRef, useState } from 'react'
import { useForm, useWatch, type Control, type Resolver } from 'react-hook-form'
import { z } from 'zod'
import { errorMessage, KeelApiError } from '../../api/client'
import { splitErrorRecord } from '../../actions/actions'
import { useCreateObject, useDeleteObject, useMeta, useNewObject, useObject, usePatchObject, versionOf } from '../../api/hooks'
import type { Row } from '../../api/types'
import { useKeel } from '../../context'
import { formatValue } from '../../format'
import { canWriteObject, detailMembers, findDetailView, findEntity, isEditable, layoutOf } from '../../model'
import type { DetailViewProps } from '../../registry/registry'
import { parseFrom, prefillDisplay, prefillFromSearch, splitCollectionErrors, type LinesBody } from '../../schema/collections'
import { createBody, patchBody, toFormValues, type FormValues } from '../../schema/formValues'
import { entityFormSchema } from '../../schema/metaZod'
import { paths } from '../../shell/paths'
import { useViewSearch } from '../../shell/views/ViewHost'
import { ActionBar } from '../common/ActionBar'
import { ProblemAlert, ViewProblem } from '../common/ProblemAlert'
import { Slot } from '../common/Slot'
import { StateBadge } from '../common/StateMenu'
import { appearanceFor } from '../appearance'
import { AggregatedGrid, type LinesFormValues } from './AggregatedGrid'
import { CollectionTabs } from './CollectionTabs'
import { DetailCrumbs } from './DetailCrumbs'
import { LayoutRenderer } from './LayoutRenderer'
import { useAggregated, type DetailFormValues } from './useAggregated'
import { RemoteChangeBanner } from './RemoteChangeBanner'
import { registerEditing } from '../../live/editing'
import { LeaveGuard } from './LeaveGuard'
import { t } from '../../i18n/i18n'
import { WhyLink } from '../../admin/WhyLink'
import { ControllerRuntime } from '../../controllers/runtime'
import { ControllerScope } from '../../controllers/ControllerScope'
import { ClientActions } from '../../controllers/ClientActions'
import { useDetailControllers, withControllerRequired } from '../../controllers/useDetailControllers'
import { BusinessTimeLine } from '../../calendar/BusinessTimeLine'
import { WorkCalendarPanel } from '../../calendar/WorkCalendarPanel'

const isConflict = (error: unknown) => error instanceof KeelApiError && error.isConcurrencyConflict

/**
 * Model-driven detail form: layout from meta.detailView.layout (groups, tabs, collections; a named view via `viewId`), Conditional
 * Appearance on the live form values (hide / read-only / style; UI only), validation from a zod schema built from meta, read-only members
 * where the caller cannot write (type, member or — via $canWrite — this object), Save (PATCH of dirty members only) / Create (POST) / Delete (confirmation modal).
 * Create forms start from the server's defaults (GET /new: initializers and EntityLogic.OnCreated) and URL prefills (`?ProductId=…`
 * from a collection tab); server validation errors (400 `errors`) are shown on their fields, object-level ones above the form;
 * calculated members are shown read-only; server actions run on the loaded object (enabled per its `$actions`).
 * Aggregated collections are edited inline and saved with the object; other collections are tabs below the form. Writes send
 * the loaded `$version` (If-Match): a concurrent change shows a conflict alert with Reload.
 */
export function DetailView({ entity, id, renderExtra, viewId }: DetailViewProps) {
  const mode = id ? 'edit' : 'create'
  const { newObjectDefaults, user } = useKeel()
  const view = findDetailView(entity, viewId)
  const navigate = useNavigate()
  // The view's own search parameters (a view kept alive in an inactive tab must not see the active tab's).
  const search = useViewSearch()
  const from = parseFrom(search.from)
  const searchKey = JSON.stringify(search ?? {})
  const object = useObject(entity.id, id)
  const meta = useMeta()
  const owner = mode === 'create' && from ? findEntity(meta.data, from.entityId) : undefined
  const ownerObject = useObject(owner?.id ?? '', owner ? from!.id : undefined)
  const aggregated = useAggregated(entity, id)
  const { parts } = aggregated
  const members = useMemo(
    () => detailMembers(entity, view).filter((m) => mode === 'edit' || !m.calculated),
    [entity, view, mode],
  )
  const fresh = useNewObject(entity.id, mode === 'create' && entity.operations.create)
  const schema = useMemo(() => {
    const base = entityFormSchema(entity, mode, members)
    if (parts.length === 0) return base
    const lines: Record<string, z.ZodType> = {}
    for (const p of parts) lines[p.collection.name] = z.array(entityFormSchema(p.element, p.element.operations.create ? 'create' : 'edit', p.members))
    return base.extend(lines)
  }, [entity, mode, members, parts])
  const defaults = useMemo(() => (mode === 'create' ? newObjectDefaults(entity) : {}), [mode, entity, newObjectDefaults])
  // eslint-disable-next-line react-hooks/exhaustive-deps -- searchKey is the content of `search`
  const prefill = useMemo(() => (mode === 'create' ? prefillFromSearch(entity, search) : {}), [mode, entity, searchKey])
  const [serverError, setServerError] = useState<unknown>(null)
  const [generalErrors, setGeneralErrors] = useState<string[]>([])
  const [lineErrors, setLineErrors] = useState<Record<string, Record<number, string[]>>>({})
  const [conflict, setConflict] = useState(false)
  const [confirmDelete, setConfirmDelete] = useState(false)

  const valuesOf = (source: Row | null, rows: Record<string, Row[]>): DetailFormValues => ({
    ...toFormValues(members, source),
    ...aggregated.lineValues(rows),
  })
  // View controllers (registry.registerController): created before the form, whose resolver adds the members they make required.
  const [controllerRuntime] = useState(() => new ControllerRuntime())
  const form = useForm<DetailFormValues>({
    resolver: withControllerRequired(zodResolver(schema) as unknown as Resolver<DetailFormValues>, controllerRuntime),
    defaultValues: valuesOf(mode === 'create' ? { ...defaults, ...prefill } : null, {}),
    values:
      object.data && !aggregated.isLoading
        ? valuesOf(object.data, aggregated.rows)
        : mode === 'create' && fresh.data
          ? valuesOf({ ...fresh.data, ...defaults, ...prefill }, {})
          : undefined,
    mode: 'onTouched',
  })
  const control = form.control as unknown as Control<FormValues>
  const values = useWatch({ control }) as FormValues
  const appearance = useMemo(
    () => appearanceFor(entity, 'detail', values, { userId: user?.id, tenantId: user?.tenantId, now: new Date() }),
    [entity, values, user],
  )
  const create = useCreateObject(entity.id)
  const patch = usePatchObject(entity.id, id)
  const remove = useDeleteObject(entity.id)
  // Live updates: a clean form simply refetches; a dirty one is never refetched (it would overwrite the typed values) — it shows
  // the remote-change banner instead, and a later save takes the existing 409 conflict path.
  const [remote, setRemote] = useState<'update' | 'delete' | null>(null)
  const isDirty = form.formState.isDirty
  const dirtyRef = useRef(isDirty)
  // Navigations the form makes itself (after create or delete) are never blocked by the unsaved-changes guard.
  const leavingRef = useRef(false)
  useEffect(() => {
    dirtyRef.current = isDirty
  }, [isDirty])
  useEffect(() => {
    leavingRef.current = false
  }, [entity.id, id])
  useEffect(() => {
    if (mode !== 'edit' || !id) return
    return registerEditing(entity.id, id, { isDirty: () => dirtyRef.current, onRemoteChange: setRemote })
  }, [mode, entity.id, id])
  const controllers = useDetailControllers({
    runtime: controllerRuntime,
    entity,
    viewId: view.id,
    mode,
    form,
    current: object.data ?? null,
    ready: mode === 'edit' ? !!object.data && !aggregated.isLoading : !fresh.isLoading,
    refresh: () => void Promise.all([object.refetch(), aggregated.refetch()]),
  })

  if (mode === 'create' && !entity.operations.create) {
    return <ViewProblem error={new Error(t('detail.cannotCreate', { entity: entity.caption }))}><DetailCrumbs entity={entity} current={t('common.new')} from={from} /></ViewProblem>
  }
  if (object.error) {
    return <ViewProblem error={object.error}><DetailCrumbs entity={entity} current={entity.caption} from={from} /></ViewProblem>
  }
  if ((mode === 'edit' && (object.isLoading || aggregated.isLoading)) || (mode === 'create' && fresh.isLoading)) {
    return (
      <Group justify="center" mt="xl">
        <Loader size="sm" aria-label={t('common.loading')} />
      </Group>
    )
  }

  const current: Row | null = object.data ?? null
  // Create forms: display texts of references prefilled from the owner (the lookup shows "Widget", not its key).
  const fieldObject = current ?? prefillDisplay(entity, prefill, owner, ownerObject.data)
  const ownerWritable = mode === 'create' ? entity.operations.create : canWriteObject(entity, current)
  const canSaveAny = members.some((m) => isEditable(entity, m, mode, current)) || (ownerWritable && parts.length > 0)
  const displayValue = entity.display && current ? formatValue(current[entity.display], members.find((m) => m.name === entity.display)?.dataType ?? 'string') : ''
  const title = mode === 'create' ? `New ${entity.caption}` : displayValue || entity.caption

  const clearErrors = () => {
    setServerError(null)
    setGeneralErrors([])
    setLineErrors({})
  }

  const fail = (error: unknown, action: string, submitted: Record<string, LinesBody> = {}) => {
    if (isConflict(error)) {
      clearErrors()
      setConflict(true)
      return
    }
    let errors = error instanceof KeelApiError && error.status === 400 ? error.fieldErrors : {}
    const lines = parts.filter((p) => submitted[p.collection.name])
    if (lines.length > 0) {
      const split = splitCollectionErrors(
        errors,
        lines.map((p) => ({ name: p.collection.name, members: p.members, rowOf: submitted[p.collection.name]!.rowOf })),
      )
      for (const [path, message] of Object.entries(split.cells)) form.setError(path, { type: 'server', message }, { shouldFocus: true })
      setLineErrors(split.rows)
      errors = split.rest
    }
    const { fields, general } = splitErrorRecord(errors, members)
    for (const [name, message] of Object.entries(fields)) form.setError(name, { type: 'server', message }, { shouldFocus: true })
    const mapped = Object.keys(errors).length > 0 || (lines.length > 0 && error instanceof KeelApiError && error.status === 400)
    setServerError(mapped ? null : error)
    setGeneralErrors(general)
    notifications.show({ color: 'red', title: t('detail.failed', { action }), message: errorMessage(error) })
  }

  /** Creates or patches; resolves true when saved. `leaving`: the leave guard navigates afterwards (no redirect to the new object). */
  const persist = async (formValues: DetailFormValues, leaving: boolean): Promise<boolean> => {
    clearErrors()
    const lines = aggregated.bodies(formValues, mode === 'create' ? {} : aggregated.rows)
    try {
      if (mode === 'create') {
        const body = createBody(entity, members, formValues as FormValues, { ...defaults, ...prefill })
        for (const [name, part] of Object.entries(lines)) body[name] = part.items
        const result = await create.mutateAsync(body)
        notifications.show({ color: 'green', title: t('detail.created'), message: t('detail.createdDetail', { entity: entity.caption }) })
        const key = entity.key ? result.object[entity.key] : undefined
        form.reset(valuesOf(result.object, {}))
        dirtyRef.current = false
        controllers.saved(result.object)
        if (leaving) return true
        leavingRef.current = true
        // Created from an owner's collection tab: the new object's breadcrumbs lead back to the owner.
        if (key) await navigate({ to: paths.detail(entity.id, String(key)), search: from ? { from: search.from } : {}, replace: true })
        else await navigate({ to: from ? paths.detail(from.entityId, from.id) : paths.list(entity.id) })
        return true
      }
      const body = patchBody(entity, members, formValues as FormValues, form.formState.dirtyFields as Record<string, unknown>)
      for (const [name, part] of Object.entries(lines)) body[name] = part.items
      if (Object.keys(body).length === 0) {
        notifications.show({ color: 'gray', title: t('detail.nothingToSave'), message: t('detail.noChanges') })
        return true
      }
      const saved = await patch.mutateAsync({ body, version: versionOf(current) })
      form.reset(valuesOf({ ...current, ...saved }, aggregated.latestRows()))
      dirtyRef.current = false
      controllers.saved({ ...current, ...saved })
      notifications.show({ color: 'green', title: t('detail.saved'), message: t('detail.savedDetail', { entity: entity.caption }) })
      return true
    } catch (error) {
      fail(error, mode === 'create' ? 'Create' : 'Save', lines)
      return false
    }
  }
  const submit = async (leaving: boolean): Promise<boolean> => {
    // Controllers run before validation: they may cancel, or change values that are then validated and saved.
    if (!(await controllers.saving())) return false
    let saved = false
    await form.handleSubmit(async (formValues) => {
      saved = await persist(formValues, leaving)
    })()
    return saved
  }
  const save = () => submit(false)

  const reload = async () => {
    const [loaded, rows] = await Promise.all([object.refetch(), aggregated.refetch()])
    if (loaded.data) form.reset(valuesOf(loaded.data, rows))
    clearErrors()
    setConflict(false)
    setRemote(null)
  }

  const doDelete = async () => {
    if (!id) return
    try {
      await remove.mutateAsync({ id, version: versionOf(current) })
      setConfirmDelete(false)
      leavingRef.current = true
      notifications.show({ color: 'green', title: t('detail.deleted'), message: t('detail.deletedDetail', { entity: entity.caption }) })
      await navigate({ to: from ? paths.detail(from.entityId, from.id) : paths.list(entity.id) })
    } catch (error) {
      setConfirmDelete(false)
      fail(error, t('common.delete'))
    }
  }

  const onConflict = () => setConflict(true)
  const dirty = form.formState.isDirty
  return (
    <ControllerScope runtime={controllerRuntime}>
      <Stack gap="sm" className="keel-detail" data-entity={entity.id}>
        <DetailCrumbs
          entity={entity}
          current={mode === 'create' ? (from ? t('common.newOf', { entity: entity.caption }) : t('common.new')) : title}
          from={from}
          objectId={mode === 'create' ? undefined : id}
        />
        <Group justify="space-between" wrap="wrap" gap="xs">
          <Group gap="xs">
            <Title order={1} fz="lg" fw={650}>
              {title}
            </Title>
            {mode === 'edit' && current
              ? (entity.stateMachines ?? []).map((machine) => <StateBadge key={machine.id} machine={machine} value={current[machine.member]} />)
              : null}
            {mode === 'edit' && id && (entity.stateMachines?.length ?? 0) > 0 ? (
              <ScheduleButton kind="subscription" label={t('schedules.watch')} draft={() => watchDraft(entity, id, title)} testId="keel-detail-watch" />
            ) : null}
            {dirty ? (
              <Badge color="yellow" variant="light" radius="sm" tt="none" c="var(--mantine-color-text)">
                {t('detail.unsaved')}
              </Badge>
            ) : null}
            {view.caption ? (
              <Badge color="blue" variant="light" radius="sm" tt="none" data-testid="keel-view-caption">
                {view.caption}
              </Badge>
            ) : null}
            {mode === 'edit' && !canWriteObject(entity, current) ? (
              <Badge color="gray" variant="light" radius="sm" tt="none">
                {t('common.readOnly')}
              </Badge>
            ) : null}
            {mode === 'edit' && id ? <WhyLink entityId={entity.id} id={id} /> : null}
          </Group>
          <ActionBar
            entity={entity}
            context={mode}
            object={current}
            canSave={canSaveAny}
            dirty={dirty}
            saving={create.isPending || patch.isPending}
            onSave={() => void save()}
            onNew={() => void navigate({ to: paths.create(entity.id) })}
            onDelete={() => setConfirmDelete(true)}
            onRefresh={mode === 'edit' ? () => void Promise.all([object.refetch(), aggregated.refetch()]) : undefined}
            onActionError={(error) => (isConflict(error) ? (onConflict(), true) : false)}
          />
        </Group>
        {mode === 'edit' && id && current && entity.businessZone ? <BusinessTimeLine entityId={entity.id} id={id} /> : null}
        <Slot name="detailView.header" entity={entity} object={current} mode={mode} />
        {controllers.snapshot.clientActions.some((a) => a.target === 'toolbar') ? (
          <Group gap="xs" data-testid="keel-detail-toolbar">
            <ClientActions target="toolbar" targets={current ? [current] : []} />
          </Group>
        ) : null}
        {remote && !conflict ? <RemoteChangeBanner op={remote} onReload={() => void reload()} onDismiss={() => setRemote(null)} /> : null}
        {conflict ? (
          <Alert color="orange" variant="light" title={t('detail.conflictTitle')} role="alert" data-testid="keel-conflict">
            <Text fz="sm">{t('detail.conflictDetail')}</Text>
            <Button size="xs" mt="xs" variant="default" onClick={() => void reload()} data-testid="keel-conflict-reload">
              {t('common.reload')}
            </Button>
          </Alert>
        ) : null}
        {serverError ? <ProblemAlert error={serverError} /> : null}
        {aggregated.error ? <ProblemAlert error={aggregated.error} title={t('detail.linesFailed')} /> : null}
        {generalErrors.length > 0 ? (
          <Alert color="red" variant="light" title={t('detail.correct')} role="alert" data-testid="keel-object-errors">
            {generalErrors.map((message) => (
              <Text key={message} fz="sm">
                {message}
              </Text>
            ))}
          </Alert>
        ) : null}
        <Paper withBorder radius="sm" p="md">
          <form
            noValidate
            onSubmit={(e) => {
              e.preventDefault()
              // Nested lists (collections in tabs) live inside the form: Enter in their search box must not save the object.
              const origin = ((e.nativeEvent as SubmitEvent).submitter ?? document.activeElement) as Element | null
              if (origin?.closest('.keel-list-nested') || document.activeElement?.closest('.keel-list-nested')) return
              void save()
            }}
            aria-label={t('detail.form', { entity: entity.caption })}
          >
            <LayoutRenderer
              entity={entity}
              layout={layoutOf(entity, view)}
              mode={mode}
              members={members}
              control={control}
              linesControl={form.control as unknown as Control<LinesFormValues>}
              object={current}
              fieldObject={fieldObject}
              id={id}
              parts={view.layout ? parts : []}
              aggregatedRows={aggregated.rows}
              ownerWritable={ownerWritable}
              lineErrors={lineErrors}
              errors={form.formState.errors}
              appearance={appearance}
              memberStates={controllers.snapshot.members}
              onConflict={onConflict}
            />
            {!view.layout && parts.length > 0 ? (
              <Stack gap="sm" mt="md">
                {parts.map((part) => (
                  <AggregatedGrid
                    key={part.collection.id}
                    owner={entity}
                    part={part}
                    control={form.control as unknown as Control<LinesFormValues>}
                    originals={aggregated.rows[part.collection.name] ?? []}
                    readOnly={!ownerWritable}
                    rowErrors={lineErrors[part.collection.name]}
                  />
                ))}
              </Stack>
            ) : null}
            <button type="submit" hidden aria-hidden tabIndex={-1} />
          </form>
        </Paper>
        {mode === 'edit' && current ? <WorkCalendarPanel entity={entity} object={current} /> : null}
        {renderExtra?.({ entity, values, object: current, mode })}
        {/* Older servers send no layout: collections stay in tabs below the form. */}
        {!view.layout && mode === 'edit' && id && current ? <CollectionTabs entity={entity} id={id} object={current} onConflict={onConflict} /> : null}
        <LeaveGuard
          entityCaption={entity.caption}
          isDirty={() => dirtyRef.current && !leavingRef.current}
          onSave={() => submit(true)}
          canSave={canSaveAny}
          dirty={dirty}
          title={mode === 'create' ? undefined : title}
        />
        <Modal opened={confirmDelete} onClose={() => setConfirmDelete(false)} title={t('detail.deleteTitle', { entity: entity.caption })} centered>
          <Stack gap="md">
            <Text fz="sm">
              {displayValue ? t('detail.deleteNamed', { name: displayValue }) : t('detail.deleteUnnamed')}
            </Text>
            <Group justify="flex-end" gap="xs">
              <Button variant="default" size="xs" onClick={() => setConfirmDelete(false)}>
                {t('common.cancel')}
              </Button>
              <Button color="red" size="xs" loading={remove.isPending} onClick={() => void doDelete()} data-autofocus>
                {t('common.delete')}
              </Button>
            </Group>
          </Stack>
        </Modal>
      </Stack>
    </ControllerScope>
  )
}
