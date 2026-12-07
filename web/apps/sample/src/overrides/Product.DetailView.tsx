import { formatNumber, t, type DetailExtraContext, type DetailViewProps } from '@keel/react'
import { Group, Paper, Stack, Text, Title } from '@mantine/core'
import type { ComponentType } from 'react'
import { ProductMeta, ProductUpdateSchema, type Product } from '../generated/keel.g'

/** Typed input of the pricing panel, taken from the generated (keel emit ts) zod schema. */
const PricingInput = ProductUpdateSchema.pick({ Price: true, Cost: true })

/**
 * Override of the Product detail view (file name = view id "Product.DetailView"). Renders the framework DetailView and
 * adds a read-only "Pricing ratios" panel (Margin % and Markup %) computed from the live form values — only when the caller
 * can read Cost. The absolute Margin is the entity's calculated member, shown by the form itself.
 */
export default function ProductDetailView({ Default, ...props }: DetailViewProps & { Default: ComponentType<DetailViewProps> }) {
  const costReadable = props.entity.members.some((m) => m.name === ProductMeta.fields.Cost && m.canRead)
  return <Default {...props} renderExtra={costReadable ? (ctx) => <PricingPanel ctx={ctx} /> : undefined} />
}

function PricingPanel({ ctx }: { ctx: DetailExtraContext }) {
  const parsed = PricingInput.safeParse({
    Price: ctx.values[ProductMeta.fields.Price] ?? undefined,
    Cost: ctx.values[ProductMeta.fields.Cost] ?? undefined,
  })
  const input: Pick<Product, 'Price' | 'Cost'> = parsed.success ? parsed.data : {}
  const price = input.Price
  const cost = input.Cost
  const margin = price !== undefined && cost !== undefined ? price - cost : undefined
  const marginPct = margin !== undefined && price ? (margin / price) * 100 : undefined
  const markupPct = margin !== undefined && cost ? (margin / cost) * 100 : undefined
  const fmt = (v: number | undefined) => (v === undefined ? '–' : `${formatNumber(v, 'decimal', 2)} %`)
  return (
    <Paper withBorder radius="sm" p="md" data-testid="pricing-panel" aria-labelledby="pricing-title">
      <Stack gap="xs">
        <Title order={2} fz="sm" id="pricing-title">
          {t('sample.pricingRatios')}
        </Title>
        <Group gap="xl">
          <Metric id="margin-pct" label={t('sample.marginPct')} value={fmt(marginPct)} negative={marginPct !== undefined && marginPct < 0} />
          <Metric id="markup-pct" label={t('sample.markupPct')} value={fmt(markupPct)} negative={markupPct !== undefined && markupPct < 0} />
        </Group>
        <Text fz="xs">{t('sample.pricingNote')}</Text>
      </Stack>
    </Paper>
  )
}

function Metric({ id, label, value, negative }: { id: string; label: string; value: string; negative: boolean }) {
  return (
    <div>
      <Text fz="xs" fw={600}>
        {label}
      </Text>
      <Text fz="lg" fw={650} c={negative ? 'red.8' : undefined} data-testid={`pricing-${id}`}>
        {value}
      </Text>
    </div>
  )
}
