import { Alert, Button, Group, Modal, Stack, Stepper } from '@mantine/core'
import { useMediaQuery } from '@mantine/hooks'
import { useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import type { ImportCommitMode, ImportInspection, ImportResultCounts, ImportSummary, ImportWarning } from '../../api/importTypes'
import type { EntityMeta } from '../../api/types'
import { useKeel } from '../../context'
import { formatNumber } from '../../format'
import { currentTimeZone, t } from '../../i18n/i18n'
import { browserTimeZone } from '../../i18n/zone'
import { canPreview, initialMapping, isStale, mappingRequest, problemMessage, progressPercent, type MappingState } from './importModel'
import { MappingStep } from './MappingStep'
import { PreviewStep, RunProgress } from './PreviewStep'
import { ResultStep } from './ResultStep'
import { UploadStep } from './UploadStep'
import { useImportRun } from './useImportRun'

export interface ImportWizardProps {
  entity: EntityMeta
  onClose: () => void
}

interface Preview {
  hash: string
  summary: ImportSummary
  warnings: ImportWarning[]
}

const n = (value: number) => formatNumber(value, 'int64')

/** The import wizard: Upload → Map columns → Preview → Result. Closing while a stream runs asks first and aborts it. */
export function ImportWizard({ entity, onClose }: ImportWizardProps) {
  const { client } = useKeel()
  const queryClient = useQueryClient()
  const small = useMediaQuery('(max-width: 48em)')
  const [step, setStep] = useState(0)
  const [inspection, setInspection] = useState<ImportInspection | null>(null)
  const [mapping, setMapping] = useState<MappingState | null>(null)
  const [preview, setPreview] = useState<Preview | null>(null)
  const [result, setResult] = useState<{ counts: ImportResultCounts | null; committed: number; error: string | null } | null>(null)
  const [error, setError] = useState<{ message: string; stale: boolean } | null>(null)
  const [committing, setCommitting] = useState(false)
  const run = useImportRun()

  const onInspected = (next: ImportInspection) => {
    setInspection(next)
    setMapping(initialMapping(next, currentTimeZone() ?? browserTimeZone()))
    setPreview(null)
  }

  const runPreview = async () => {
    if (!inspection || !mapping) return
    setError(null)
    const state = await run.run((signal) => client.imports.preview(inspection.importId, mappingRequest(mapping), signal))
    if (state.result && 'hash' in state.result) {
      setPreview({ hash: state.result.hash, summary: state.result.summary, warnings: state.result.warnings ?? [] })
      setStep(2)
    } else if (state.error) setError({ message: problemMessage(state.error), stale: false })
  }

  const commit = async (mode: ImportCommitMode, reason: string | undefined) => {
    if (!inspection || !preview) return
    setError(null)
    setCommitting(true)
    const state = await run.run((signal) =>
      client.imports.commit(inspection.importId, { mode, hash: preview.hash, ...(reason ? { reason } : {}) }, signal))
    setCommitting(false)
    if (state.error && isStale(state.error)) {
      setError({ message: problemMessage(state.error), stale: true })
      return
    }
    const counts = state.result && 'created' in state.result ? state.result : null
    setResult({ counts, committed: state.progress?.committed ?? 0, error: state.error ? problemMessage(state.error) : null })
    setStep(3)
    void queryClient.invalidateQueries({ queryKey: ['keel', 'entity', entity.id] })
  }

  const close = () => {
    if (run.running && !window.confirm(t('import.confirmClose'))) return
    run.abort()
    if (result) void queryClient.invalidateQueries({ queryKey: ['keel', 'entity', entity.id] })
    onClose()
  }

  const discard = async () => {
    run.abort()
    if (inspection && !result) await client.imports.discard(inspection.importId).catch(() => undefined)
    onClose()
  }

  const progressText = committing ? 'import.committing' : 'import.previewing'
  return (
    <Modal opened onClose={close} size="90%" fullScreen={!!small} title={t('import.wizardTitle', { entity: entity.caption })}
      data-testid="keel-import-wizard" closeOnClickOutside={false}>
      <Stepper active={step} size="sm" allowNextStepsSelect={false} onStepClick={(s) => !run.running && step < 3 && setStep(s)}>
        <Stepper.Step label={t('import.step.upload')}>
          <UploadStep entity={entity} inspection={inspection} onInspected={onInspected} />
        </Stepper.Step>
        <Stepper.Step label={t('import.step.map')}>
          {inspection && mapping ? <MappingStep inspection={inspection} mapping={mapping} onChange={setMapping} /> : null}
        </Stepper.Step>
        <Stepper.Step label={t('import.step.preview')}>
          {inspection && preview ? (
            <PreviewStep importId={inspection.importId} hash={preview.hash} summary={preview.summary} warnings={preview.warnings}
              maxAtomicRows={inspection.limits.maxAtomicRows} committing={committing} onCommit={(m, r) => void commit(m, r)} />
          ) : null}
        </Stepper.Step>
        <Stepper.Completed>
          {inspection && result ? <ResultStep importId={inspection.importId} result={result.counts} committed={result.committed} error={result.error} /> : null}
        </Stepper.Completed>
      </Stepper>
      <Stack gap="sm" mt="md">
        {run.running ? (
          <RunProgress text={t(progressText, { done: n(run.progress?.done ?? 0), total: n(run.total) })} percent={progressPercent(run.progress, run.total)} />
        ) : null}
        {error ? (
          <Alert color={error.stale ? 'yellow' : 'red'} title={error.stale ? undefined : t('import.failedTitle')} data-testid="keel-import-error">
            {error.message}
            {error.stale ? (
              <Button size="xs" variant="light" ml="sm" onClick={() => void runPreview()}>
                {t('import.previewAgain')}
              </Button>
            ) : null}
          </Alert>
        ) : null}
        <Group justify="space-between">
          {step < 3 ? (
            <Button variant="subtle" color="gray" onClick={() => void discard()} disabled={run.running} data-testid="keel-import-discard">
              {t('import.discard')}
            </Button>
          ) : (
            <span />
          )}
          <Group gap="xs">
            {step > 0 && step < 3 ? (
              <Button variant="default" disabled={run.running} onClick={() => setStep(step - 1)}>
                {t('import.back')}
              </Button>
            ) : null}
            {step === 0 ? (
              <Button disabled={!inspection} onClick={() => setStep(1)} data-testid="keel-import-next">
                {t('import.next')}
              </Button>
            ) : null}
            {step === 1 ? (
              <Button disabled={!mapping || !canPreview(mapping)} loading={run.running} onClick={() => void runPreview()} data-testid="keel-import-preview">
                {t('import.runPreview')}
              </Button>
            ) : null}
            {step === 3 ? (
              <Button onClick={close} data-testid="keel-import-close">
                {t('import.close')}
              </Button>
            ) : null}
          </Group>
        </Group>
      </Stack>
    </Modal>
  )
}
