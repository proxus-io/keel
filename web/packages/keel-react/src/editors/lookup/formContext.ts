import { createContext, useContext } from 'react'
import type { Control } from 'react-hook-form'
import type { FormValues } from '../../schema/formValues'

/**
 * The react-hook-form control of the form an editor is bound to (provided by MemberField). Lets an editor watch other members, e.g. a
 * dependent lookup's `dataSource.dependsOn` parameters. Null outside a detail form (grid cells, filters): editors fall back to `object`.
 */
export const EditorFormContext = createContext<Control<FormValues> | null>(null)

export const useEditorForm = (): Control<FormValues> | null => useContext(EditorFormContext)
