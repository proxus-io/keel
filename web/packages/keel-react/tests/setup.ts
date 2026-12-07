/**
 * Pins the process time zone so results never depend on the machine: UTC by default, or KEEL_TEST_TZ (scripts/ci.sh runs the suite a
 * second time with KEEL_TEST_TZ=America/Chicago to catch code that reads the browser's local zone). Locales are always passed
 * explicitly in tests (never the machine's LANG).
 */
process.env.TZ = process.env.KEEL_TEST_TZ || 'UTC'
