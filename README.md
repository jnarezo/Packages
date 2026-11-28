# Packages landing page

The Astro site lives in `site/` and uses the Packages app icon and screenshots
from the Windows app’s `main` branch. Release downloads point to v1.1.0.

## Local development

Use Node.js 24 or newer and the pnpm version pinned in `package.json`.

```sh
pnpm install --frozen-lockfile
pnpm dev
```

The development server supports hot reload. To preview the production build:

```sh
pnpm build
pnpm start
```

Run `pnpm lint`, `pnpm format:check`, and `pnpm check` to validate changes.
Run `pnpm format` to apply formatting. Use Conventional Commit messages.

## GitHub Pages

Push changes to the `landing` branch of `jnarezo/Packages`. The **GitHub Pages**
workflow checks the site, reads the configured Pages URL and base path, and
deploys the resulting static build to `https://fishcake.dev/Packages/`.
The repository uses **GitHub Actions** as its Pages source and allows
`landing` deployments to the `github-pages` environment.

When issuing a new release, update the version in `site/src/pages/index.astro`
and confirm that the four download filenames and runtime requirements match
the release assets and installation instructions.
