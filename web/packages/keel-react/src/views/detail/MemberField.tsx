import { Text } from '@mantine/core'
import { Controller, type Control } from 'react-hook-form'
import type { EntityMeta, MemberMeta, Row } from '../../api/types'
import { useKeel } from '../../context'
import { EditorFormContext } from '../../editors/lookup/formContext'
import type { FormValues } from '../../schema/formValues'

export interface MemberFieldProps {
  entity: EntityMeta
  member: MemberMeta
  control: Control<FormValues>
  readOnly: boolean
  object: Row | null
}

/**
 * One detail-view field: resolves the editor from the registry (alias → reference → data type) and binds it to the form; the form's
 * control is provided to the editor (EditorFormContext) so dependent lookups can watch their parameters.
 */
export function MemberField({ entity, member, control, readOnly, object }: MemberFieldProps) {
  const { registry } = useKeel()
  const Editor = registry.editorFor(member)
  const id = `keel-${entity.name}-${member.name}`
  if (!Editor) {
    return (
      <Text fz="sm" c="red">
        No editor registered for {member.dataType}
      </Text>
    )
  }
  return (
    <EditorFormContext.Provider value={control}>
      <Controller
        control={control}
        name={member.name}
        render={({ field, fieldState }) => (
          <Editor
            entity={entity}
            member={member}
            id={id}
            label={member.caption}
            value={field.value}
            onChange={(v) => field.onChange(v)}
            onBlur={field.onBlur}
            readOnly={readOnly}
            required={member.required || (!member.nullable && member.dataType !== 'boolean' && member.dataType !== 'string')}
            error={fieldState.error?.message}
            object={object}
          />
        )}
      />
    </EditorFormContext.Provider>
  )
}
