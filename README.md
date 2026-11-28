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

Publish this branch’s site source to the default branch of
`packages/packages.github.io` and select **GitHub Actions** under
**Settings → Pages → Source**. Run the **GitHub Pages** workflow manually if the
first push occurred before setting the source. The workflow validates changes,
builds the static site, and deploys default-branch builds from that repository
to the root of `https://packages.github.io/`.

When issuing a new release, update the version in `site/src/pages/index.astro`
and confirm that the four download filenames and runtime requirements match
the release assets and installation instructions.
