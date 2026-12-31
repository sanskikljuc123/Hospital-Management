# frontend-web

The web frontend of Hospital Management: React 18, TypeScript, Redux Toolkit, antd, Vite, signed in through Keycloak.

- **Run it:** [Getting started](../Readme.md#getting-started) in the root Readme; its settings: [docs/SAMPLE_DATA.md](../docs/SAMPLE_DATA.md#settings-of-the-web-frontend).
- **Scripts:** `npm run dev`, `npm run build`, `npm run lint` (ESLint), `npm run format` and
  `npm run format:check` (Prettier), `npm test` (component tests, Vitest),
  `npx stryker run --mutate <files>` (mutation testing; it changes files in place while it runs, so commit or stash
  first).
- **How it is tested:** [docs/testing/TEST_STRATEGY.md](../docs/testing/TEST_STRATEGY.md); the gates a change must
  pass: [docs/testing/QUALITY_GATES.md §1](../docs/testing/QUALITY_GATES.md#1-gates).
