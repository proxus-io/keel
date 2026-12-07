import { Anchor, Code, Divider, List, Stack, Text, Title } from '@mantine/core'
import { Link } from '@tanstack/react-router'
import type { ReactNode } from 'react'
import { parseMarkdown, type Block, type Inline } from './markdown'

const inline = (nodes: readonly Inline[]): ReactNode[] =>
  nodes.map((node, i) => {
    switch (node.type) {
      case 'text':
        return node.text
      case 'strong':
        return <strong key={i}>{inline(node.children)}</strong>
      case 'em':
        return <em key={i}>{inline(node.children)}</em>
      case 'code':
        return <Code key={i}>{node.text}</Code>
      case 'link':
        return node.href.startsWith('/') ? (
          <Anchor key={i} component={Link} to={node.href}>{inline(node.children)}</Anchor>
        ) : (
          <Anchor key={i} href={node.href} target="_blank" rel="noopener noreferrer nofollow">{inline(node.children)}</Anchor>
        )
    }
  })

const block = (b: Block, i: number): ReactNode => {
  switch (b.type) {
    case 'heading':
      return <Title key={i} order={(b.level + 2) as 3 | 4 | 5 | 6}>{inline(b.children)}</Title>
    case 'paragraph':
      return <Text key={i} fz="sm">{inline(b.children)}</Text>
    case 'list':
      return (
        <List key={i} type={b.ordered ? 'ordered' : 'unordered'} size="sm" spacing={2}>
          {b.items.map((item, j) => <List.Item key={j}>{inline(item)}</List.Item>)}
        </List>
      )
    case 'code':
      return <Code key={i} block>{b.text}</Code>
    case 'rule':
      return <Divider key={i} />
  }
}

/** Renders the safe Markdown subset of {@link parseMarkdown} (text only: raw HTML is shown literally, never interpreted). */
export function SafeMarkdown({ source }: { source: string }) {
  return <Stack gap={6} className="keel-markdown">{parseMarkdown(source).map(block)}</Stack>
}
