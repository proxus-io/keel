import { execFileSync } from 'node:child_process'
import { resolve } from 'node:path'

/** DEMO_RESET=1: drop and re-seed keel_demo before the run (deterministic data); default: use the stack as it is. */
export default function globalSetup() {
  if (process.env.DEMO_RESET !== '1') return
  execFileSync(resolve(import.meta.dirname, '../../../../../scripts/demo-stack.sh'), ['reset'], { stdio: 'inherit' })
}
